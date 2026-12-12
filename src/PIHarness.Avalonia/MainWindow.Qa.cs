// Created: 2026-12-11
// Purpose: Automated end-to-end UI verification (--qa-verify-dir) for Avalonia:
//          isolated synthetic seeding, 6 interactive checks covering Overview,
//          sidebar management/scrolling, @// completion/chips, 960x640 chat rendering,
//          find/scroll-to-latest continuity, SettingsWindow persistence, and screenshots.

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Avalonia.Presentation;
using PIHarness.Core.Models;
using PIHarness.Core.Rpc;

namespace PIHarness.Avalonia;

public partial class MainWindow
{
    private sealed record QaCheckResult(string Name, bool Passed, string Detail);

    private static void PrepareQaSeedData(string fullQaDir, string sessionRoot, string namesDir)
    {
        if (Directory.Exists(sessionRoot))
        {
            Directory.Delete(sessionRoot, recursive: true);
        }

        Directory.CreateDirectory(sessionRoot);

        var workspaceRoot = Path.Combine(fullQaDir, "workspace");
        if (Directory.Exists(workspaceRoot))
        {
            Directory.Delete(workspaceRoot, recursive: true);
        }

        var namesParent = Path.GetDirectoryName(Path.GetFullPath(namesDir));
        if (!string.IsNullOrWhiteSpace(namesParent) &&
            Path.GetFullPath(namesParent).StartsWith(fullQaDir, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(namesParent))
            {
                Directory.Delete(namesParent, recursive: true);
            }
        }

        Directory.CreateDirectory(namesDir);

        var projAlpha = Path.Combine(workspaceRoot, "project-alpha");
        var projBeta = Path.Combine(workspaceRoot, "project-beta");
        var projGamma = Path.Combine(workspaceRoot, "project-gamma");
        Directory.CreateDirectory(Path.Combine(projAlpha, "src"));
        Directory.CreateDirectory(Path.Combine(projAlpha, "notes"));
        Directory.CreateDirectory(Path.Combine(projAlpha, "assets"));
        Directory.CreateDirectory(projBeta);
        Directory.CreateDirectory(projGamma);

        File.WriteAllText(
            Path.Combine(projAlpha, "src", "Program.cs"),
            "Console.WriteLine(\"Pi Harbor QA Alpha\");\n",
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(projAlpha, "src", "CameraController.cs"),
            "public sealed class CameraController { public int ExposureMs => 12; }\n",
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(projAlpha, "README.md"),
            "# Project Alpha\n\nSynthetic workspace for Avalonia QA.\n",
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(projAlpha, "notes", "design spec.md"),
            "# Design Spec\n\nQuoted path verification target.\n",
            new UTF8Encoding(false));

        var now = DateTimeOffset.UtcNow;

        WriteRichQaSession(Path.Combine(sessionRoot, "session-01-rich.jsonl"), projAlpha, now.AddMinutes(-15));

        for (var index = 2; index <= 6; index++)
        {
            WriteSimpleQaSession(
                Path.Combine(sessionRoot, $"session-{index:D2}-alpha.jsonl"),
                projAlpha,
                $"Alpha 任务 #{index:D2} — 模块校验",
                now.AddHours(-index),
                tokens: 400 + index * 50);
        }

        for (var index = 7; index <= 11; index++)
        {
            WriteSimpleQaSession(
                Path.Combine(sessionRoot, $"session-{index:D2}-beta.jsonl"),
                projBeta,
                $"Beta 任务 #{index:D2} — 管线联调",
                now.AddDays(-(index - 5)),
                tokens: 550 + index * 30);
        }

        for (var index = 12; index <= 16; index++)
        {
            WriteSimpleQaSession(
                Path.Combine(sessionRoot, $"session-{index:D2}-gamma.jsonl"),
                projGamma,
                $"Gamma 任务 #{index:D2} — 末尾回归",
                now.AddDays(-(index - 7)),
                tokens: 300 + index * 25);
        }

        WriteSimpleQaSession(
            Path.Combine(sessionRoot, "session-17-archived.jsonl"),
            projGamma,
            "已归档历史任务 #17",
            now.AddDays(-12),
            tokens: 260);
    }

    private static void WriteSimpleQaSession(
        string filePath,
        string cwd,
        string title,
        DateTimeOffset timestamp,
        long tokens)
    {
        var lines = new List<string>
        {
            JsonSerializer.Serialize(new
            {
                type = "session",
                version = 3,
                id = Path.GetFileNameWithoutExtension(filePath),
                cwd,
                timestamp = timestamp.AddMinutes(-5),
            }),
            JsonSerializer.Serialize(new
            {
                type = "session_info",
                id = "info-1",
                parentId = (string?)null,
                timestamp = timestamp.AddMinutes(-4),
                name = title,
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "u1",
                parentId = "info-1",
                timestamp = timestamp.AddMinutes(-2),
                message = new
                {
                    role = "user",
                    content = $"执行 {title}",
                },
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "a1",
                parentId = "u1",
                timestamp,
                message = new
                {
                    role = "assistant",
                    content = new object[]
                    {
                        new { type = "text", text = $"{title} 已完成校验。" },
                    },
                    usage = new
                    {
                        input = tokens / 2,
                        output = tokens - tokens / 2,
                        cacheRead = 0,
                        cacheWrite = 0,
                        reasoning = 0,
                        totalTokens = tokens,
                    },
                },
            }),
        };

        File.WriteAllLines(filePath, lines, new UTF8Encoding(false));
    }

    private static void WriteRichQaSession(string filePath, string cwd, DateTimeOffset now)
    {
        var lines = new List<string>
        {
            JsonSerializer.Serialize(new
            {
                type = "session",
                version = 3,
                id = "session-01-rich",
                cwd,
                timestamp = now.AddMinutes(-40),
            }),
            JsonSerializer.Serialize(new
            {
                type = "session_info",
                id = "rich-info",
                parentId = (string?)null,
                timestamp = now.AddMinutes(-39),
                name = "跨平台对话渲染与工具错误验收会话 — Alpha",
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "u1",
                parentId = "rich-info",
                timestamp = now.AddMinutes(-35),
                message = new
                {
                    role = "user",
                    content = "请检查相机模块渲染、工具失败原因与图表预览，FIND_TARGET_TOKEN。",
                },
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "a1-tools",
                parentId = "u1",
                timestamp = now.AddMinutes(-34),
                message = new
                {
                    role = "assistant",
                    content = new object[]
                    {
                        new
                        {
                            type = "thinking",
                            thinking = "先检查 `src/CameraController.cs` 并运行校验命令，确认工具成功与失败卡片表现。",
                        },
                        new
                        {
                            type = "toolCall",
                            id = "call_read_1",
                            name = "read",
                            arguments = new { path = "src/CameraController.cs" },
                        },
                        new
                        {
                            type = "toolCall",
                            id = "call_bash_2",
                            name = "bash",
                            arguments = new { command = "dotnet test --filter CameraExposure" },
                        },
                    },
                    usage = new { input = 800, output = 320, cacheRead = 120, cacheWrite = 0, reasoning = 90, totalTokens = 1330 },
                },
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "tr1",
                parentId = "a1-tools",
                timestamp = now.AddMinutes(-33),
                message = new
                {
                    role = "toolResult",
                    toolCallId = "call_read_1",
                    toolName = "read",
                    isError = false,
                    content = new object[]
                    {
                        new { type = "text", text = "public sealed class CameraController { public int ExposureMs => 12; }" },
                    },
                },
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "tr2",
                parentId = "tr1",
                timestamp = now.AddMinutes(-32),
                message = new
                {
                    role = "toolResult",
                    toolCallId = "call_bash_2",
                    toolName = "bash",
                    isError = true,
                    content = new object[]
                    {
                        new { type = "text", text = "exit code 1: FAIL CheckCameraExposure\nExpected 12ms, got 0ms" },
                    },
                },
            }),
            JsonSerializer.Serialize(new
            {
                type = "message",
                id = "a1-final",
                parentId = "tr2",
                timestamp = now.AddMinutes(-31),
                message = new
                {
                    role = "assistant",
                    content = new object[]
                    {
                        new
                        {
                            type = "text",
                            text = "## 检查报告 (FIND_TARGET_TOKEN)\n\n" +
                                   "已定位 `CameraController` 曝光参数异常，下面是修复示例：\n\n" +
                                   "```csharp\npublic int ResolveExposureMs(int raw)\n{\n    return raw <= 0 ? 12 : raw;\n}\n```\n\n" +
                                   "| 检查项 | 状态 | 说明 |\n| --- | --- | --- |\n| 读取源码 | ✓ 成功 | `src/CameraController.cs` |\n| 单元测试 | ✕ 失败 | `CheckCameraExposure` |\n\n" +
                                   "输出缩略图预览：\n\n![输出预览](assets/preview.png)",
                        },
                    },
                    usage = new { input = 920, output = 460, cacheRead = 180, cacheWrite = 0, reasoning = 0, totalTokens = 1560 },
                },
            }),
        };

        var previousId = "a1-final";
        for (var turn = 2; turn <= 10; turn++)
        {
            var userId = $"u{turn}";
            var assistantId = $"a{turn}";
            var turnTime = now.AddMinutes(-30 + turn * 2);
            var marker = turn == 2 ? " FIND_TARGET_TOKEN" : string.Empty;

            lines.Add(JsonSerializer.Serialize(new
            {
                type = "message",
                id = userId,
                parentId = previousId,
                timestamp = turnTime.AddMinutes(-1),
                message = new
                {
                    role = "user",
                    content = $"第 {turn} 轮追问：请核对长列表虚拟化、滚动锚点与布局稳定性。{marker}",
                },
            }));

            lines.Add(JsonSerializer.Serialize(new
            {
                type = "message",
                id = assistantId,
                parentId = userId,
                timestamp = turnTime,
                message = new
                {
                    role = "assistant",
                    content = new object[]
                    {
                        new
                        {
                            type = "text",
                            text = $"第 {turn} 轮结论：已确认消息流高度、边框对比度与最小窗口响应正常。\n\n" +
                                   $"- 校验轮次：`#{turn}`\n" +
                                   $"- 目标标记：{(string.IsNullOrEmpty(marker) ? "常规段落" : "FIND_TARGET_TOKEN")}" +
                                   (turn == 10
                                       ? "\n\n$$N = \\frac{f_{line}}{H} = \\frac{21839}{4000} \\approx 5.46 \\text{ 帧/s}$$\n\n- 产出文件：`src/CameraController.cs` 与 [设计规范](<notes/design spec.md>)"
                                       : string.Empty),
                        },
                    },
                    usage = new { input = 300, output = 180, cacheRead = 0, cacheWrite = 0, reasoning = 0, totalTokens = 480 },
                },
            }));

            previousId = assistantId;
        }

        File.WriteAllLines(filePath, lines, new UTF8Encoding(false));
    }

    private static PiRpcClient CreateQaRpcClient()
    {
        return new PiRpcClient(options =>
        {
            if (OperatingSystem.IsWindows())
            {
                const string script =
                    "$ErrorActionPreference='Stop';" +
                    "while($null -ne ($line=[Console]::In.ReadLine())){" +
                    "if([string]::IsNullOrWhiteSpace($line)){continue};" +
                    "$req=$line|ConvertFrom-Json;" +
                    "$id=$req.id;$cmd=$req.type;" +
                    "$data=switch($cmd){" +
                    "'get_state'{@{sessionName='';model=@{provider='demo';id='model-a'};sessionFile=$env:PI_QA_SESSION}};" +
                    "'get_available_models'{@{models=@(@{provider='demo';id='model-a';name='Demo Model A'},@{provider='demo';id='model-b';name='Demo Model B'})}};" +
                    "'get_commands'{@{commands=@(@{name='explain';description='解释当前代码';source='skill'})}};" +
                    "'set_model'{@{provider=$req.provider;id=$req.modelId;name=$req.modelId}};" +
                    "default{@{}}" +
                    "};" +
                    "$resp=@{id=$id;type='response';command=$cmd;success=$true;data=$data}|ConvertTo-Json -Compress -Depth 6;" +
                    "[Console]::Out.WriteLine($resp);[Console]::Out.Flush()" +
                    "}";
                var info = new ProcessStartInfo
                {
                    FileName = "powershell",
                    WorkingDirectory = options.WorkingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                info.ArgumentList.Add("-NoProfile");
                info.ArgumentList.Add("-Command");
                info.ArgumentList.Add(script);
                info.Environment["PI_QA_SESSION"] = options.SessionPath ?? string.Empty;
                return info;
            }
            else
            {
                const string script =
                    "while IFS= read -r line; do " +
                    "id=$(printf '%s\\n' \"$line\" | sed -n 's/.*\"id\":\"\\([^\"]*\\)\".*/\\1/p'); " +
                    "cmd=$(printf '%s\\n' \"$line\" | sed -n 's/.*\"type\":\"\\([^\"]*\\)\".*/\\1/p'); " +
                    "case \"$cmd\" in " +
                    "get_state) printf '{\"id\":\"%s\",\"type\":\"response\",\"command\":\"get_state\",\"success\":true,\"data\":{\"sessionName\":\"\",\"model\":{\"provider\":\"demo\",\"id\":\"model-a\"},\"sessionFile\":\"%s\"}}\\n' \"$id\" \"$PI_QA_SESSION\" ;; " +
                    "get_available_models) printf '{\"id\":\"%s\",\"type\":\"response\",\"command\":\"get_available_models\",\"success\":true,\"data\":{\"models\":[{\"provider\":\"demo\",\"id\":\"model-a\",\"name\":\"Demo Model A\"},{\"provider\":\"demo\",\"id\":\"model-b\",\"name\":\"Demo Model B\"}]}}\\n' \"$id\" ;; " +
                    "get_commands) printf '{\"id\":\"%s\",\"type\":\"response\",\"command\":\"get_commands\",\"success\":true,\"data\":{\"commands\":[{\"name\":\"explain\",\"description\":\"Explain code\",\"source\":\"skill\"}]}}\\n' \"$id\" ;; " +
                    "set_model) printf '{\"id\":\"%s\",\"type\":\"response\",\"command\":\"set_model\",\"success\":true,\"data\":{\"provider\":\"demo\",\"id\":\"model-b\",\"name\":\"Demo Model B\"}}\\n' \"$id\" ;; " +
                    "*) printf '{\"id\":\"%s\",\"type\":\"response\",\"command\":\"%s\",\"success\":true,\"data\":{}}\\n' \"$id\" \"$cmd\" ;; " +
                    "esac; " +
                    "done";
                var info = new ProcessStartInfo
                {
                    FileName = "/bin/sh",
                    WorkingDirectory = options.WorkingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add(script);
                info.Environment["PI_QA_SESSION"] = options.SessionPath ?? string.Empty;
                return info;
            }
        });
    }

    private async Task<bool> RunQaVerificationAsync(string qaDir)
    {
        var fullQaDir = Path.GetFullPath(qaDir);
        Directory.CreateDirectory(fullQaDir);

        var projAlpha = Path.Combine(fullQaDir, "workspace", "project-alpha");
        WriteSamplePng(Path.Combine(projAlpha, "assets", "preview.png"));

        var checks = new List<QaCheckResult>();
        void Record(string name, bool passed, string detail) => checks.Add(new QaCheckResult(name, passed, detail));

        // ---- Check 1: Overview & Usage (M unit + 4-granularity curve) ----
        _viewModel.IsOverviewVisible = true;
        await _viewModel.RefreshOverviewAsync();
        await SettleUiAsync(120);

        UsageGranularityList.SelectedIndex = 0; // 小时
        await SettleUiAsync(40);
        var hourlyPts = _viewModel.ActiveUsagePoints.Count;
        UsageGranularityList.SelectedIndex = 2; // 月
        await SettleUiAsync(40);
        var monthlyPts = _viewModel.ActiveUsagePoints.Count;
        UsageGranularityList.SelectedIndex = 3; // 年
        await SettleUiAsync(40);
        var yearlyPts = _viewModel.ActiveUsagePoints.Count;
        UsageGranularityList.SelectedIndex = 1; // 天 (默认展示)
        await SettleUiAsync(80);
        var dailyPts = _viewModel.ActiveUsagePoints.Count;

        var check1Ok =
            OverviewPanel.IsVisible &&
            _viewModel.UsageDays.Count == 28 &&
            _viewModel.UsageDays.Any(day => day.Usage.Tokens > 0) &&
            _viewModel.TodayTokens.EndsWith(" M", StringComparison.Ordinal) &&
            _viewModel.MonthTokens.EndsWith(" M", StringComparison.Ordinal) &&
            hourlyPts == 24 &&
            dailyPts == 30 &&
            monthlyPts == 12 &&
            yearlyPts >= 5 &&
            _viewModel.RecentSessions.Count == 8;
        await CaptureWindowAsync(Path.Combine(fullQaDir, "01-overview.png"));
        Record(
            "Check 1 (Overview & Usage)",
            check1Ok,
            $"OverviewVisible={OverviewPanel.IsVisible}, UsageDays={_viewModel.UsageDays.Count}, RecentSessions={_viewModel.RecentSessions.Count}, TodayTokens={_viewModel.TodayTokens}, MonthTokens={_viewModel.MonthTokens}, TrendPoints=({hourlyPts}/{dailyPts}/{monthlyPts}/{yearlyPts})");

        // ---- Check 2: Sidebar Management & Compact Space ----
        var allSessions = _viewModel.Projects.SelectMany(project => project.Sessions).Select(item => item.Session).ToArray();
        var archivedTarget = allSessions.FirstOrDefault(s => Path.GetFileName(s.SessionPath) == "session-17-archived.jsonl");
        var starredTarget = allSessions.FirstOrDefault(s => Path.GetFileName(s.SessionPath) == "session-02-alpha.jsonl");
        if (archivedTarget is not null)
        {
            await _viewModel.SetArchivedAsync([archivedTarget], true);
        }

        if (starredTarget is not null)
        {
            await _viewModel.ToggleStarAsync(starredTarget);
        }

        Width = 1040;
        Height = 640;
        WindowState = WindowState.Normal;
        await SettleUiAsync(100);

        SessionFilterList.SelectedIndex = 1; // 已归档
        await SettleUiAsync();
        var archivedCountInFilter = _viewModel.Projects.Sum(project => project.Sessions.Count);

        SessionFilterList.SelectedIndex = 2; // 全部
        await SettleUiAsync();
        var allCountInFilter = _viewModel.Projects.Sum(project => project.Sessions.Count);

        SessionFilterList.SelectedIndex = 0; // 未归档
        await SettleUiAsync();
        var unarchivedCountInFilter = _viewModel.Projects.Sum(project => project.Sessions.Count);

        var expectedCwds = new HashSet<string>(
            _viewModel.Projects.Select(project => Path.GetFullPath(project.Cwd)),
            StringComparer.OrdinalIgnoreCase);
        var folderPlusButtons = SessionTree
            .GetVisualDescendants()
            .OfType<Button>()
            .Where(button => Equals(button.Content, "＋"))
            .ToArray();
        var folderPlusValid = folderPlusButtons.Length > 0 &&
                              folderPlusButtons.All(button => button.Tag is string cwd &&
                                                              Directory.Exists(cwd) &&
                                                              expectedCwds.Contains(Path.GetFullPath(cwd)));

        var sidebarScroll = SessionTree.FindAncestorOfType<ScrollViewer>();
        var nestedScrollCount = SessionTree.GetVisualDescendants().OfType<ScrollViewer>().Count();

        _viewModel.RecentSessionGroup.IsExpanded = false;
        await SettleUiAsync();
        var collapsedRecent = !_viewModel.RecentSessionGroup.IsExpanded;
        var firstProjectAfterCollapse = SessionTree
            .GetVisualDescendants()
            .OfType<Border>()
            .FirstOrDefault(border => border.DataContext is SessionItemViewModel);
        var compactProjectTopY = firstProjectAfterCollapse?.TranslatePoint(new Point(0, 0), SessionTree)?.Y ?? double.PositiveInfinity;

        _viewModel.RecentSessionGroup.IsExpanded = true;
        await SettleUiAsync();

        var orderedSidebarSessions = _viewModel.Projects.SelectMany(project => project.Sessions).ToArray();
        var fifteenthSession = orderedSidebarSessions.Length >= 15 ? orderedSidebarSessions[14] : null;
        if (sidebarScroll is not null)
        {
            sidebarScroll.ScrollToEnd();
            await SettleUiAsync(100);
        }

        var fifteenthBorder = fifteenthSession is null
            ? null
            : SessionTree.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(border => ReferenceEquals(border.DataContext, fifteenthSession) && border.Classes.Contains("session-card"));
        var fifteenthPoint = fifteenthBorder is not null && sidebarScroll is not null
            ? fifteenthBorder.TranslatePoint(new Point(0, 0), sidebarScroll)
            : null;
        var reachedFifteenth = sidebarScroll is not null &&
                               sidebarScroll.Offset.Y > 0 &&
                               fifteenthPoint is { Y: >= -4 } point &&
                               point.Y < sidebarScroll.Bounds.Height + 4;

        await CaptureWindowAsync(Path.Combine(fullQaDir, "02-sidebar-compact.png"));
        var check2Ok =
            archivedCountInFilter == 1 &&
            allCountInFilter >= 17 &&
            unarchivedCountInFilter >= 16 &&
            !string.IsNullOrWhiteSpace(_viewModel.SessionStatistics) &&
            !string.IsNullOrWhiteSpace(SessionStatisticsText.Text) &&
            folderPlusValid &&
            sidebarScroll is not null &&
            nestedScrollCount == 0 &&
            collapsedRecent &&
            compactProjectTopY < 160 &&
            _viewModel.RecentSessionGroup.IsExpanded &&
            reachedFifteenth;
        Record(
            "Check 2 (Sidebar Management & Compact Space)",
            check2Ok,
            $"Filters(unarchived={unarchivedCountInFilter},archived={archivedCountInFilter},all={allCountInFilter}), Stats='{_viewModel.SessionStatistics}', FolderPlus={folderPlusButtons.Length}, SingleScroll={sidebarScroll is not null && nestedScrollCount == 0}, CompactProjectY={compactProjectTopY:F1}, ScrollOffsetY={sidebarScroll?.Offset.Y ?? -1:F1}, Reached15th={reachedFifteenth}");

        // ---- Check 3: @ / / Completion & File Chips ----
        var richSession = _viewModel.Projects
            .SelectMany(project => project.Sessions)
            .First(item => Path.GetFileName(item.SessionPath) == "session-01-rich.jsonl")
            .Session;
        await _viewModel.OpenSessionAsync(richSession);
        await SettleUiAsync(120);

        PromptBox.Focus();
        PromptBox.Text = "/";
        PromptBox.CaretIndex = 1;
        var slashPopupVisible = await WaitUntilAsync(
            () => CompletionPanel.IsVisible && CompletionList.ItemCount > 0,
            1500);

        PromptBox.Text = "@";
        PromptBox.CaretIndex = 1;
        var atPopupVisible = await WaitUntilAsync(
            () => CompletionPanel.IsVisible &&
                  CompletionList.ItemCount > 0 &&
                  !string.Equals(CompletionHint.Text, "正在查找…", StringComparison.Ordinal),
            3000);

        var fileSuggestions = CompletionList.ItemsSource?.OfType<ComposerSuggestion>().ToArray() ?? [];
        var chosenFile = fileSuggestions.FirstOrDefault(s => s.Label.Contains("design spec", StringComparison.OrdinalIgnoreCase))
                         ?? fileSuggestions.FirstOrDefault(s => s.IsFile);
        var acceptedChipOk = false;
        var expandedPath = string.Empty;
        if (chosenFile is not null)
        {
            CompletionList.SelectedItem = chosenFile;
            AcceptCompletion();
            await SettleUiAsync();

            var chipVisual = FileReferencesList
                .GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(border => border.DataContext is FileReferenceViewModel);
            expandedPath = _viewModel.Active.ExpandFileReferences(PromptBox.Text ?? string.Empty).Trim();
            acceptedChipOk =
                _viewModel.FileReferences.Count == 1 &&
                chipVisual is not null &&
                (PromptBox.Text?.Contains("〔文件1〕", StringComparison.Ordinal) ?? false) &&
                string.Equals(expandedPath, chosenFile.InsertText.Trim(), StringComparison.Ordinal) &&
                expandedPath.StartsWith('"') &&
                expandedPath.EndsWith('"');
        }

        // Re-open @ completion while keeping the chip visible for screenshot evidence.
        PromptBox.Text = (PromptBox.Text ?? string.Empty) + "@";
        PromptBox.CaretIndex = PromptBox.Text.Length;
        var secondPopupVisible = await WaitUntilAsync(
            () => CompletionPanel.IsVisible &&
                  CompletionList.ItemCount > 0 &&
                  !string.Equals(CompletionHint.Text, "正在查找…", StringComparison.Ordinal),
            3000);
        await SettleUiAsync(80);
        await CaptureWindowAsync(Path.Combine(fullQaDir, "03-composer-completion.png"));

        CloseCompletion();
        PromptBox.Text = string.Empty;
        _viewModel.InputText = string.Empty;
        _viewModel.Active.FileReferences.Clear();
        await SettleUiAsync();

        var check3Ok = slashPopupVisible && atPopupVisible && acceptedChipOk && secondPopupVisible;
        Record(
            "Check 3 (@// Completion & File Chips)",
            check3Ok,
            $"SlashVisible={slashPopupVisible}, AtVisible={atPopupVisible}, AtItems={fileSuggestions.Length}, ChipCount={fileSuggestions.Length > 0 && acceptedChipOk}, ExpandedPath={expandedPath}, SecondPopup={secondPopupVisible}");

        // ---- Check 4: Conversation Rendering, Tool Error, 960x640 Min-Size Header ----
        var extraSessions = _viewModel.Projects
            .SelectMany(project => project.Sessions)
            .Where(item => Path.GetFileName(item.SessionPath) != "session-01-rich.jsonl")
            .Take(3)
            .Select(item => item.Session)
            .ToArray();
        foreach (var extra in extraSessions)
        {
            await _viewModel.OpenSessionAsync(extra);
        }

        await _viewModel.OpenSessionAsync(richSession);
        Width = 960;
        Height = 640;
        WindowState = WindowState.Normal;
        SessionTree.FindAncestorOfType<ScrollViewer>()?.ScrollToHome();
        await SettleUiAsync(100);

        _viewModel.Messages.Add(new ChatItemViewModel(
            ChatItemKind.Queued,
            "排队追问：请核对 960×640 最小窗口下排队撤回与样式表现。"));

        var activityGroup = _viewModel.DisplayMessages.FirstOrDefault(item => item.Kind == ChatItemKind.ActivityGroup);
        if (activityGroup is not null)
        {
            activityGroup.IsExpanded = true;
            foreach (var child in activityGroup.Children)
            {
                if (child.Kind == ChatItemKind.Tool && child.IsError)
                {
                    child.IsExpanded = true;
                }
            }
        }

        var turn1Assistant = _viewModel.DisplayMessages.FirstOrDefault(
            item => item.Kind == ChatItemKind.Assistant && item.Text.Contains("检查报告", StringComparison.Ordinal));
        if (turn1Assistant is not null)
        {
            MessageList.ScrollIntoView(turn1Assistant);
        }

        var renderReady = await WaitUntilAsync(() =>
        {
            var hasToolErrorCard = MessageList.GetVisualDescendants().OfType<Border>()
                .Any(border => border.Classes.Contains("tool-card") && border.Classes.Contains("tool-error"));
            var hasCodeCopyBtn = MessageList.GetVisualDescendants().OfType<Button>()
                .Any(button => button.Classes.Contains("harbor-code-copy"));
            var hasLocalThumb = MessageList.GetVisualDescendants().OfType<WrapPanel>()
                .Where(panel => panel.Classes.Contains("harbor-image-strip"))
                .SelectMany(panel => panel.GetVisualDescendants().OfType<Image>())
                .Any(image => image.Source is not null);
            return hasToolErrorCard && hasCodeCopyBtn && hasLocalThumb;
        }, 4000);
        await SettleUiAsync(100);

        var hasCurrentSidebarCard = SessionTree.GetVisualDescendants().OfType<Border>()
            .Any(border => border.Classes.Contains("session-card") && border.Classes.Contains("current"));
        var hasActiveTab = ConversationTabs.GetVisualDescendants().OfType<Border>()
            .Any(border => border.Classes.Contains("tab-chip") && border.Classes.Contains("active"));
        var headerTitleBlock = this.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(block =>
                block.Text == _viewModel.CurrentTitle &&
                block.TextTrimming == TextTrimming.CharacterEllipsis &&
                Equals(ToolTip.GetTip(block), _viewModel.CurrentTitle));
        var headerTitleWidth = headerTitleBlock?.Bounds.Width ?? 0;
        var hasErrorBadge = MessageList.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.Classes.Contains("tool-status-badge") && block.Classes.Contains("tool-error"));
        var hasQueuedItem = _viewModel.DisplayMessages.Any(item => item.Kind == ChatItemKind.Queued);

        await CaptureWindowAsync(Path.Combine(fullQaDir, "04-chat-minsize.png"));
        var check4Ok =
            Bounds.Width <= 965 &&
            Bounds.Height <= 645 &&
            _viewModel.OpenConversations.Count >= 4 &&
            hasCurrentSidebarCard &&
            hasActiveTab &&
            headerTitleWidth > 80 &&
            renderReady &&
            hasErrorBadge &&
            hasQueuedItem;
        Record(
            "Check 4 (Conversation Rendering, Tool Error, 960x640 Header)",
            check4Ok,
            $"Window={Bounds.Width:F0}x{Bounds.Height:F0}, Tabs={_viewModel.OpenConversations.Count}, CurrentCard={hasCurrentSidebarCard}, ActiveTab={hasActiveTab}, HeaderTitleWidth={headerTitleWidth:F1}, RenderReady={renderReady}, ErrorBadge={hasErrorBadge}, Queued={hasQueuedItem}");

        // ---- Check 5: Find Highlight & Scroll-to-Latest Continuity ----
        OnReturnToLatestClick(ReturnToLatestButton, new RoutedEventArgs());
        await WaitUntilAsync(() => !ReturnToLatestButton.IsVisible && _scrollCoordinator.IsFollowingLatest, 2000);
        await SettleUiAsync(80);

        OnWindowKeyDown(this, new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.F,
            KeyModifiers = KeyModifiers.Control,
        });
        await SettleUiAsync();
        var findOpened = FindPanel.IsVisible;

        FindBox.Text = "FIND_TARGET_TOKEN";
        await SettleUiAsync(100);
        var matchCount = _findCoordinator.Matches.Count;
        MoveFind(1);
        await SettleUiAsync(100);

        var hasHighlightedVisual = await WaitUntilAsync(
            () => _findCoordinator.CurrentMatch is { IsHighlighted: true } &&
                  MessageList.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("highlighted")),
            2000);

        var scrollViewer = EnsureMessageScrollViewer();
        if (scrollViewer is not null)
        {
            var distanceBefore = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y);
            if (distanceBefore <= 80)
            {
                scrollViewer.Offset = new Vector(0, Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - 360));
                await SettleUiAsync(100);
            }
        }

        var distanceWhenScrolledUp = scrollViewer is null
            ? 0
            : Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y);
        var returnButtonVisibleUp = ReturnToLatestButton.IsVisible;

        await CaptureWindowAsync(Path.Combine(fullQaDir, "05-find-and-scroll.png"));

        OnReturnToLatestClick(ReturnToLatestButton, new RoutedEventArgs());
        var returnedToBottom = await WaitUntilAsync(() =>
        {
            if (scrollViewer is null)
            {
                return false;
            }

            var dist = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y);
            return !ReturnToLatestButton.IsVisible && _scrollCoordinator.IsFollowingLatest && dist <= 5;
        }, 2500);
        var distanceAfterReturn = scrollViewer is null
            ? double.PositiveInfinity
            : Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y);

        CloseFindBar();
        await SettleUiAsync();

        var check5Ok =
            findOpened &&
            matchCount >= 2 &&
            hasHighlightedVisual &&
            distanceWhenScrolledUp > 50 &&
            returnButtonVisibleUp &&
            returnedToBottom &&
            !FindPanel.IsVisible;
        Record(
            "Check 5 (Find Highlight & Scroll-to-Latest Continuity)",
            check5Ok,
            $"FindOpened={findOpened}, Matches={matchCount}, HighlightedVisual={hasHighlightedVisual}, ScrolledUpGap={distanceWhenScrolledUp:F1}, ReturnVisibleUp={returnButtonVisibleUp}, ReturnedGap={distanceAfterReturn:F1}, ReturnHidden={ !ReturnToLatestButton.IsVisible }");

        // ---- Check 6: SettingsWindow & Clean Isolated Exit ----
        var realManagementFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Pi Harbor",
            "session-management.json");
        var realExistedBefore = File.Exists(realManagementFile);
        var realWriteBefore = realExistedBefore ? File.GetLastWriteTimeUtc(realManagementFile) : DateTime.MinValue;

        var initialControlsMatched = false;
        var settingsDialog = new SettingsWindow(_viewModel, () =>
        {
            ApplyGlobalHotkey();
            UpdateShellBadge();
        });
        settingsDialog.Opened += (_, _) =>
        {
            initialControlsMatched =
                settingsDialog.CloseToTrayCheck.IsChecked == _viewModel.CloseToTrayEnabled &&
                settingsDialog.ToastCheck.IsChecked == _viewModel.ToastNotificationsEnabled &&
                settingsDialog.FlashCheck.IsChecked == _viewModel.FlashWindowEnabled &&
                settingsDialog.HotkeyCheck.IsChecked == _viewModel.GlobalHotkeyEnabled &&
                string.Equals(settingsDialog.IdleRecycleBox.Text, _viewModel.IdleRecycleMinutes.ToString(), StringComparison.Ordinal);

            settingsDialog.CloseToTrayCheck.IsChecked = false;
            settingsDialog.ToastCheck.IsChecked = false;
            settingsDialog.FlashCheck.IsChecked = true;
            settingsDialog.HotkeyCheck.IsChecked = false;
            settingsDialog.IdleRecycleBox.Text = "42";

            Dispatcher.UIThread.Post(
                () => settingsDialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
                DispatcherPriority.Background);
        };

        var dialogSaved = await settingsDialog.ShowDialog<bool?>(this) == true;
        await SettleUiAsync();

        var isolatedManagementFile = Path.Combine(fullQaDir, "names", "session-management.json");
        var isolatedJson = File.Exists(isolatedManagementFile)
            ? await File.ReadAllTextAsync(isolatedManagementFile, new UTF8Encoding(false))
            : string.Empty;
        var isolatedPersisted =
            isolatedJson.Contains("\"IdleRecycleMinutes\":42", StringComparison.Ordinal) &&
            isolatedJson.Contains("\"CloseToTray\":false", StringComparison.Ordinal);

        var realExistedAfter = File.Exists(realManagementFile);
        var realWriteAfter = realExistedAfter ? File.GetLastWriteTimeUtc(realManagementFile) : DateTime.MinValue;
        var realUntouched = realExistedBefore == realExistedAfter && realWriteBefore == realWriteAfter;
        var trayDisabledInQa = !WindowBoundsHelper.ShouldHideToTray(closeToTrayEnabled: true, isTrayAvailable: true, qaMode: _qaMode);

        var check6Ok =
            initialControlsMatched &&
            dialogSaved &&
            !_viewModel.CloseToTrayEnabled &&
            !_viewModel.ToastNotificationsEnabled &&
            _viewModel.FlashWindowEnabled &&
            !_viewModel.GlobalHotkeyEnabled &&
            _viewModel.IdleRecycleMinutes == 42 &&
            isolatedPersisted &&
            realUntouched &&
            trayDisabledInQa;
        Record(
            "Check 6 (SettingsWindow & Clean Isolated Exit)",
            check6Ok,
            $"InitialMatch={initialControlsMatched}, Saved={dialogSaved}, IdleMinutes={_viewModel.IdleRecycleMinutes}, IsolatedFile={File.Exists(isolatedManagementFile)}, IsolatedPersisted={isolatedPersisted}, RealUntouched={realUntouched}, TrayBlockedInQa={trayDisabledInQa}");

        // ---- Check 7: Obsidian Redesign, Right Collapsible Inspector & Output File Open-With Cards ----
        Width = 1280;
        Height = 800;
        _inspectorUserExpanded = true;
        ApplyInspectorVisibility(true);
        await SettleUiAsync(150);

        var inspectorVisibleWide = InspectorPanel.IsVisible;
        var hasLastTurnDuration = !string.IsNullOrWhiteSpace(InspectorLastDurationText.Text) &&
                                  !string.Equals(InspectorLastDurationText.Text, "尚无完成轮次", StringComparison.Ordinal);
        var hasInspectorTokens = !string.IsNullOrWhiteSpace(InspectorTotalTokensText.Text) &&
                                 !string.Equals(InspectorTotalTokensText.Text, "0", StringComparison.Ordinal);
        var hasDetectedFiles = _viewModel.HasDetectedOutputFiles;

        var renderedFileCard = MessageList
            .GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(btn => btn.Classes.Contains("output-file-card"));
        var fileCardHasOpenWithMenu = renderedFileCard?.ContextMenu?.Items
            .OfType<MenuItem>()
            .Any(item => string.Equals(item.Header?.ToString(), "打开方式", StringComparison.Ordinal)) == true;

        // Also verify dedicated composer quote placeholder block (separate from PromptBox text)
        QuoteSelectedTextToComposer("N = f_line / H = 21839 / 4000 ≈ 5.46 帧/s");
        await SettleUiAsync(80);
        var quoteBlockVisible = QuotedSnippetsList.IsVisible && _viewModel.QuotedSnippets.Count == 1 && string.IsNullOrEmpty(_viewModel.InputText);

        await CaptureWindowAsync(Path.Combine(fullQaDir, "06-obsidian-inspector-and-files.png"));

        _viewModel.Active.ClearQuotedSnippets();
        await SettleUiAsync(40);

        ToggleInspectorPanel();
        await SettleUiAsync(60);
        var collapsedViaToggle = !InspectorPanel.IsVisible;

        ToggleInspectorPanel();
        await SettleUiAsync(60);
        var expandedViaToggle = InspectorPanel.IsVisible;

        var check7Ok =
            inspectorVisibleWide &&
            hasLastTurnDuration &&
            hasInspectorTokens &&
            hasDetectedFiles &&
            renderedFileCard is not null &&
            fileCardHasOpenWithMenu &&
            quoteBlockVisible &&
            collapsedViaToggle &&
            expandedViaToggle;
        Record(
            "Check 7 (Obsidian Inspector, Output File Cards & Open-With Menu)",
            check7Ok,
            $"InspectorVisible={inspectorVisibleWide}, LastDuration='{InspectorLastDurationText.Text}', TotalTokens='{InspectorTotalTokensText.Text}', DetectedFiles={_viewModel.DetectedOutputFiles.Count}, RenderedFileCard={renderedFileCard is not null}, OpenWithMenu={fileCardHasOpenWithMenu}, QuoteBlockVisible={quoteBlockVisible}, ToggleCollapse={collapsedViaToggle}, ToggleExpand={expandedViaToggle}");

        var allPassed = checks.All(c => c.Passed);
        var report = new StringBuilder();
        report.AppendLine($"Pi Harbor Avalonia QA Report — {(allPassed ? "PASS" : "FAIL")}");
        report.AppendLine($"Timestamp: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"OutputDir: {fullQaDir}");
        report.AppendLine();
        foreach (var check in checks)
        {
            report.AppendLine($"[{(check.Passed ? "PASS" : "FAIL")}] {check.Name}: {check.Detail}");
        }

        await File.WriteAllTextAsync(
            Path.Combine(fullQaDir, "qa-report.txt"),
            report.ToString(),
            new UTF8Encoding(false));

        return allPassed;
    }

    private async Task SettleUiAsync(int delayMs = 60)
    {
        await Dispatcher.UIThread.InvokeAsync(() => UpdateLayout(), DispatcherPriority.Background);
        await Task.Delay(delayMs);
        await Dispatcher.UIThread.InvokeAsync(() => UpdateLayout(), DispatcherPriority.Render);
    }

    private async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2500)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            await SettleUiAsync(40);
            if (predicate())
            {
                return true;
            }
        }

        return predicate();
    }

    private static void WriteSamplePng(string outputPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var previewControl = new Border
        {
            Width = 360,
            Height = 140,
            Background = new SolidColorBrush(Color.Parse("#232228")),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            Child = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#7D73EA")),
                CornerRadius = new CornerRadius(8),
                Child = new TextBlock
                {
                    Text = "Pi Harbor QA Preview",
                    Foreground = Brushes.White,
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        previewControl.Measure(new Size(360, 140));
        previewControl.Arrange(new Rect(0, 0, 360, 140));

        using var bitmap = new RenderTargetBitmap(new PixelSize(360, 140));
        bitmap.Render(previewControl);
        using var stream = File.Create(outputPath);
        #pragma warning disable CS0618
        bitmap.Save(stream);
        #pragma warning restore CS0618
    }
}
