// Created: 2026-12-11
// Purpose: Verify Phase 3 Avalonia management, Overview, SettingsWindow validation/persistence,
//          WindowBoundsHelper geometry clamping/Wayland guard, and tray/shutdown fallback contracts.

using System.Xml.Linq;
using PIHarness.App.ViewModels;
using PIHarness.Avalonia;
using PIHarness.Avalonia.Presentation;
using PIHarness.Avalonia.Shell;
using PIHarness.Core.Sessions;

namespace PIHarness.Tests;

internal static class AvaloniaManagementTests
{
    [TestCase("TEST-62A", "Overview 面板、28 天用量热力图、KPI 与最近会话绑定契约完整")]
    public static async Task OverviewControlsAndBindingsAreWiredAsync()
    {
        var document = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));

        var overviewButton = FindElementByName(document, "Button", "OverviewButton");
        AssertEx.Equal("OnOverviewClick", overviewButton.Attribute("Click")?.Value, "侧栏 Overview 按钮必须绑定 OnOverviewClick");

        var overviewPanel = FindElementByName(document, "ScrollViewer", "OverviewPanel");
        AssertEx.Equal("{Binding IsOverviewVisible}", overviewPanel.Attribute("IsVisible")?.Value, "OverviewPanel 必须绑定 IsOverviewVisible");

        var refreshButton = FindElementByName(document, "Button", "RefreshOverviewButton");
        AssertEx.Equal("OnOverviewClick", refreshButton.Attribute("Click")?.Value, "刷新用量按钮必须触发 OnOverviewClick");

        var backButton = FindElementByName(document, "Button", "OverviewBackButton");
        AssertEx.Equal("OnCloseOverviewClick", backButton.Attribute("Click")?.Value, "返回对话按钮必须绑定 OnCloseOverviewClick");
        AssertEx.Equal("{Binding HasOpenConversations}", backButton.Attribute("IsVisible")?.Value, "返回对话按钮仅在有打开会话时可见");

        var heatmap = FindElementByName(document, "ItemsControl", "UsageHeatmap");
        AssertEx.Equal("{Binding UsageDays}", heatmap.Attribute("ItemsSource")?.Value, "热力图必须绑定 UsageDays");
        AssertEx.True(heatmap.Descendants().Any(e => e.Name.LocalName == "UniformGrid" && e.Attribute("Columns")?.Value == "7"), "热力图必须使用 7 列网格");
        AssertEx.True(heatmap.Descendants().Any(e => (e.Attribute("ToolTip.Tip")?.Value ?? string.Empty).Contains("Detail", StringComparison.Ordinal)), "热力图方格必须绑定 Detail 提示");

        var recentList = FindElementByName(document, "ItemsControl", "OverviewRecentSessions");
        AssertEx.Equal("{Binding RecentSessions}", recentList.Attribute("ItemsSource")?.Value, "最近会话列表必须绑定 RecentSessions");
        AssertEx.True(recentList.Descendants().Any(e => e.Name.LocalName == "Button" && e.Attribute("Click")?.Value == "OnRecentSessionClick"), "最近会话条目必须绑定 OnRecentSessionClick");

        var xamlText = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml"));
        foreach (var binding in new[] { "{Binding TodayTokens}", "{Binding MonthTokens}", "{Binding ActiveDays}", "{Binding OverviewStatus}" })
        {
            AssertEx.True(xamlText.Contains(binding, StringComparison.Ordinal), $"MainWindow.axaml 必须绑定 {binding}");
        }

        var managementCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.Management.cs"));
        AssertEx.True(managementCode.Contains("await _viewModel.RefreshOverviewAsync()", StringComparison.Ordinal), "OnOverviewClick 必须调用 RefreshOverviewAsync");
        AssertEx.True(managementCode.Contains("await _viewModel.OpenSessionAsync(session)", StringComparison.Ordinal), "点击最近会话必须调用 OpenSessionAsync");

        using var directory = new TemporaryDirectory();
        var sessionPath = MainViewModelTests.WriteConversationSession(directory, "overview-test.jsonl");
        await using var viewModel = MainViewModelTests.CreateViewModel(directory.Path, out _);
        await viewModel.InitializeAsync();
        await viewModel.RefreshOverviewAsync();

        AssertEx.True(File.Exists(sessionPath), "测试会话文件应存在");
        AssertEx.Equal(28, viewModel.UsageDays.Count, "Overview 必须生成 28 天热力图数据");
        AssertEx.True(viewModel.RecentSessions.Count >= 1, "Overview RecentSessions 应包含最近会话");
    }

    [TestCase("TEST-62B", "侧栏筛选、整理旧会话、目录行快捷新建、统一搜索模板与完整右键菜单契约正确")]
    public static void SidebarManagementFilterAndContextMenusAreComplete()
    {
        var document = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));

        var filterList = FindElementByName(document, "ListBox", "SessionFilterList");
        AssertEx.Equal("{Binding SessionFilter, Mode=TwoWay}", filterList.Attribute("SelectedIndex")?.Value, "筛选栏必须双向绑定 SessionFilter");
        var filterItems = filterList.Elements().Where(e => e.Name.LocalName == "ListBoxItem").Select(e => e.Attribute("Content")?.Value).ToArray();
        AssertEx.Equal(3, filterItems.Length, "筛选栏必须提供 3 个范围选项");
        AssertEx.Equal("未归档", filterItems[0], "第 1 项应为 未归档");
        AssertEx.Equal("已归档", filterItems[1], "第 2 项应为 已归档");
        AssertEx.Equal("全部", filterItems[2], "第 3 项应为 全部");

        var statsText = FindElementByName(document, "TextBlock", "SessionStatisticsText");
        AssertEx.Equal("{Binding SessionStatistics}", statsText.Attribute("Text")?.Value, "统计摘要必须绑定 SessionStatistics");

        var archiveButton = FindElementByName(document, "Button", "ArchiveOlderButton");
        AssertEx.Equal("OnArchiveOlderClick", archiveButton.Attribute("Click")?.Value, "整理旧会话按钮必须绑定 OnArchiveOlderClick");

        var newSessionButton = FindElementByName(document, "Button", "NewSessionButton");
        AssertEx.True(
            newSessionButton.Descendants().Any(e => e.Name.LocalName == "MenuItem" && e.Attribute("Click")?.Value == "OnNewDefaultSessionClick") &&
            newSessionButton.Descendants().Any(e => e.Name.LocalName == "MenuItem" && e.Attribute("Click")?.Value == "OnChooseSessionFolderClick") &&
            newSessionButton.Descendants().Any(e => e.Name.LocalName == "MenuItem" && e.Attribute("Click")?.Value == "OnSetDefaultFolderClick"),
            "新建按钮下拉菜单必须包含默认目录新建、选择目录新建与设置默认目录");

        var projectTemplate = FindKeyedTemplate(document, "DataTemplate", "ProjectGroupTemplate");
        AssertEx.True(
            projectTemplate.Descendants().Any(e => e.Name.LocalName == "Button" && e.Attribute("Click")?.Value == "OnNewProjectSessionClick"),
            "ProjectGroupTemplate 文件夹行必须提供 ＋ 快捷新建按钮");
        AssertEx.True(
            projectTemplate.Descendants().Any(e => e.Name.LocalName == "MenuItem" && e.Attribute("Click")?.Value == "OnNewProjectSessionClick") &&
            projectTemplate.Descendants().Any(e => e.Name.LocalName == "MenuItem" && e.Attribute("Click")?.Value == "OnOpenProjectFolderClick"),
            "ProjectGroupTemplate 右键菜单必须包含在此文件夹新建对话和在文件管理器中打开");

        var sessionTemplate = FindKeyedTemplate(document, "DataTemplate", "SessionItemInnerTemplate");
        AssertMenuHandlers(sessionTemplate, "SessionItemInnerTemplate",
            "OnRenameSessionClick", "OnToggleStarClick", "OnMarkUnreadClick", "OnMarkReadClick", "OnArchiveSessionClick");
        AssertEx.True(
            sessionTemplate.Descendants().Any(e => e.Name.LocalName == "TextBlock" && e.Attribute("IsVisible")?.Value == "{Binding IsArchived}"),
            "SessionItemInnerTemplate 必须展示归档标识");

        var searchResults = FindElementByName(document, "ListBox", "GlobalSearchResults");
        AssertEx.Equal("{StaticResource SearchResultTemplate}", searchResults.Attribute("ItemTemplate")?.Value, "GlobalSearchResults 必须复用统一的 SearchResultTemplate");

        var searchTemplate = FindKeyedTemplate(document, "DataTemplate", "SearchResultTemplate");
        AssertEx.True(
            searchTemplate.Descendants().Any(e => e.Attribute("ToolTip.Tip")?.Value == "{Binding ToolTip}"),
            "SearchResultTemplate 必须绑定 ToolTip");
        AssertEx.True(
            searchTemplate.Descendants().Any(e => e.Name.LocalName == "ContextMenu" && e.Attribute("Opening")?.Value == "OnSearchItemContextMenuOpening"),
            "SearchResultTemplate 右键菜单必须在打开前同步星标与归档文案");
        AssertMenuHandlers(searchTemplate, "SearchResultTemplate",
            "OnRenameSessionClick", "OnToggleStarClick", "OnMarkUnreadClick", "OnMarkReadClick", "OnArchiveSessionClick");

        var managementCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.Management.cs"));
        AssertEx.True(managementCode.Contains("GetArchiveCandidates", StringComparison.Ordinal) &&
                      managementCode.Contains("SetArchivedAsync", StringComparison.Ordinal),
            "MainWindow.Management.cs 必须接入 GetArchiveCandidates 与 SetArchivedAsync");
        AssertEx.True(managementCode.Contains("MarkSessionUnreadAsync(session, true)", StringComparison.Ordinal) &&
                      managementCode.Contains("MarkSessionUnreadAsync(session, false)", StringComparison.Ordinal),
            "MainWindow.Management.cs 必须支持标为未读与标为已读");
    }

    [TestCase("TEST-62C", "SettingsWindow 空闲回收边界校验与 ShellPreferences/WindowLayoutData 跨重启持久化正确")]
    public static async Task SettingsValidationAndPreferencesLayoutPersistAcrossReloadAsync()
    {
        AssertEx.True(SettingsWindow.TryParseIdleRecycleMinutes("0", out var zero, out var err0) && zero == 0 && err0 is null, "0 应为合法空闲回收分钟数");
        AssertEx.True(SettingsWindow.TryParseIdleRecycleMinutes(" 45 ", out var fortyFive, out var err45) && fortyFive == 45 && err45 is null, "带空格合法整数应解析成功");
        AssertEx.True(SettingsWindow.TryParseIdleRecycleMinutes("240", out var maxVal, out var errMax) && maxVal == 240 && errMax is null, "上限 240 应为合法值");

        AssertEx.False(SettingsWindow.TryParseIdleRecycleMinutes("-1", out _, out var errNeg) && !string.IsNullOrWhiteSpace(errNeg), "负数必须拒绝并给出中文错误");
        AssertEx.False(SettingsWindow.TryParseIdleRecycleMinutes("241", out _, out var errOver) && !string.IsNullOrWhiteSpace(errOver), "超过 240 必须拒绝并给出中文错误");
        AssertEx.False(SettingsWindow.TryParseIdleRecycleMinutes("abc", out _, out var errAlpha) && !string.IsNullOrWhiteSpace(errAlpha), "非数字输入必须拒绝并给出中文错误");
        AssertEx.False(SettingsWindow.TryParseIdleRecycleMinutes("  ", out _, out var errEmpty) && !string.IsNullOrWhiteSpace(errEmpty), "空白输入必须拒绝并给出中文错误");

        var settingsXaml = XDocument.Load(AvaloniaSourcePath("SettingsWindow.axaml"));
        foreach (var controlName in new[] { "CloseToTrayCheck", "ToastCheck", "FlashCheck", "HotkeyCheck", "IdleRecycleBox", "ValidationErrorText", "CancelButton", "SaveButton" })
        {
            AssertEx.True(
                settingsXaml.Descendants().Any(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == controlName)),
                $"SettingsWindow.axaml 必须声明控件 {controlName}");
        }

        var settingsCode = File.ReadAllText(AvaloniaSourcePath("SettingsWindow.axaml.cs"));
        AssertEx.True(settingsCode.Contains("await _viewModel.UpdateShellPreferencesAsync(", StringComparison.Ordinal), "SettingsWindow 保存必须调用 MainViewModel.UpdateShellPreferencesAsync");

        using var directory = new TemporaryDirectory();
        var namesDir = Path.Combine(directory.Path, "harbor-state", "session-names");
        var layout = new WindowLayoutData(Left: 140, Top: 90, Width: 1180, Height: 760, Maximized: true, SidebarWidth: 336);

        await using (var first = MainViewModelTests.CreateViewModel(directory.Path, out _, namesDirectory: namesDir))
        {
            await first.InitializeAsync();
            await first.UpdateShellPreferencesAsync(
                closeToTray: false,
                toastNotifications: false,
                flashWindow: true,
                globalHotkey: false,
                idleRecycleMinutes: 35);
            await first.SaveWindowLayoutAsync(layout);
        }

        await using (var reloaded = MainViewModelTests.CreateViewModel(directory.Path, out _, namesDirectory: namesDir))
        {
            await reloaded.InitializeAsync();
            AssertEx.False(reloaded.CloseToTrayEnabled, "CloseToTrayEnabled 必须跨重启保留");
            AssertEx.False(reloaded.ToastNotificationsEnabled, "ToastNotificationsEnabled 必须跨重启保留");
            AssertEx.True(reloaded.FlashWindowEnabled, "FlashWindowEnabled 必须跨重启保留");
            AssertEx.False(reloaded.GlobalHotkeyEnabled, "GlobalHotkeyEnabled 必须跨重启保留");
            AssertEx.Equal(35, reloaded.IdleRecycleMinutes, "IdleRecycleMinutes 必须跨重启保留");

            AssertEx.NotNull(reloaded.WindowLayout, "WindowLayout 必须跨重启保留");
            AssertEx.Equal(140d, reloaded.WindowLayout!.Left, "WindowLayout.Left 必须恢复");
            AssertEx.Equal(90d, reloaded.WindowLayout.Top, "WindowLayout.Top 必须恢复");
            AssertEx.Equal(1180d, reloaded.WindowLayout.Width, "WindowLayout.Width 必须恢复");
            AssertEx.Equal(760d, reloaded.WindowLayout.Height, "WindowLayout.Height 必须恢复");
            AssertEx.True(reloaded.WindowLayout.Maximized, "WindowLayout.Maximized 必须恢复");
            AssertEx.Equal(336d, reloaded.WindowLayout.SidebarWidth, "WindowLayout.SidebarWidth 必须恢复");
        }
    }

    [TestCase("TEST-62D", "WindowBoundsHelper 越界/断屏坐标回落、最小尺寸钳制与 Wayland 定位守卫正确")]
    public static void WindowBoundsHelperClampsDisconnectedAndOversizedGeometry()
    {
        var primary = new WindowRect(0, 0, 1920, 1040);
        var secondary = new WindowRect(1920, 0, 1920, 1040);

        var disconnected = WindowBoundsHelper.ClampToWorkAreas(
            new WindowRect(2500, 120, 1200, 800),
            [primary],
            primary);
        AssertEx.True(disconnected.X >= primary.X && disconnected.Right <= primary.Right, "断开副屏后 X 必须回落到主工作区内");
        AssertEx.True(disconnected.Y >= primary.Y && disconnected.Bottom <= primary.Bottom, "断开副屏后 Y 必须回落到主工作区内");
        AssertEx.Equal(1200d, disconnected.Width, "主屏足够大时应保持原有宽度");
        AssertEx.Equal(800d, disconnected.Height, "主屏足够大时应保持原有高度");

        var negativeOffscreen = WindowBoundsHelper.ClampToWorkAreas(
            new WindowRect(-2200, -1400, 1100, 700),
            [primary],
            primary);
        AssertEx.True(negativeOffscreen.X >= 0 && negativeOffscreen.Y >= 0, "负坐标越界窗口必须重置回主工作区");
        AssertEx.True(negativeOffscreen.Right <= primary.Right && negativeOffscreen.Bottom <= primary.Bottom, "负坐标重置后不得超出主工作区");

        var tooSmall = WindowBoundsHelper.ClampToWorkAreas(
            new WindowRect(100, 100, 500, 400),
            [primary],
            primary);
        AssertEx.True(tooSmall.Width >= 960d, "过小宽度必须钳制到 >= 960");
        AssertEx.True(tooSmall.Height >= 640d, "过小高度必须钳制到 >= 640");

        var validSecondary = WindowBoundsHelper.ClampToWorkAreas(
            new WindowRect(2020, 80, 1280, 820),
            [primary, secondary],
            primary);
        AssertEx.Equal(2020d, validSecondary.X, "有效副屏位置应保留在副屏");
        AssertEx.Equal(80d, validSecondary.Y, "有效副屏 Y 应保留");

        var mixedDpiPrimary = new WindowRect(0, 0, 1920, 1080);
        var mixedDpiSecondary = new WindowRect(1920, 0, 3840, 2160);
        var mixedDpiRestored = WindowBoundsHelper.ClampToWorkAreas(
            new WindowRect(2000, 100, 1800, 1200),
            [mixedDpiPrimary, mixedDpiSecondary],
            mixedDpiPrimary,
            minWidth: 1440,
            minHeight: 960);
        AssertEx.Equal(2000d, mixedDpiRestored.X, "混合 DPI 副屏物理坐标 X=2000 必须保留在副屏");
        AssertEx.Equal(100d, mixedDpiRestored.Y, "混合 DPI 副屏物理坐标 Y=100 必须保留在副屏");
        AssertEx.Equal(1800d, mixedDpiRestored.Width, "混合 DPI 副屏物理宽度必须完整保留");
        AssertEx.Equal(1200d, mixedDpiRestored.Height, "混合 DPI 副屏物理高度必须完整保留");

        var nonFinite = WindowBoundsHelper.ClampToWorkAreas(
            new WindowRect(double.NaN, double.NegativeInfinity, -10, double.PositiveInfinity),
            [primary],
            primary);
        AssertEx.True(nonFinite.IsValid && nonFinite.Width >= 960d && nonFinite.Height >= 640d, "非法浮点坐标必须安全恢复为有效矩形");

        var prevWayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var prevSessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        try
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "wayland-0");
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
            AssertEx.Equal(OperatingSystem.IsLinux(), WindowBoundsHelper.IsWaylandSession(),
                "WAYLAND_DISPLAY 存在时仅 Linux 应识别为 Wayland");

            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "wayland");
            AssertEx.Equal(OperatingSystem.IsLinux(), WindowBoundsHelper.IsWaylandSession(),
                "XDG_SESSION_TYPE=wayland 时仅 Linux 应识别为 Wayland");

            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
            AssertEx.False(WindowBoundsHelper.IsWaylandSession(),
                "X11 会话不得误判为 Wayland");
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", prevWayland);
            Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", prevSessionType);
        }

        var boundsCode = File.ReadAllText(AvaloniaSourcePath(Path.Combine("Presentation", "WindowBoundsHelper.cs")));
        AssertEx.True(boundsCode.Contains("if (!IsWaylandSession())", StringComparison.Ordinal),
            "ApplyRestoredLayout 必须使用 IsWaylandSession 守卫 Position 赋值");
    }

    [TestCase("TEST-62E", "无托盘或 QA 模式不得隐藏窗口阻止退出，且关闭流程保持幂等回收")]
    public static async Task TrayFallbackPreventsTrappingAndShutdownIsIdempotentAsync()
    {
        AssertEx.False(WindowBoundsHelper.ShouldHideToTray(closeToTrayEnabled: true, isTrayAvailable: false, qaMode: false),
            "无托盘服务时即使启用 CloseToTray 也绝不能隐藏窗口阻止退出");
        AssertEx.False(WindowBoundsHelper.ShouldHideToTray(closeToTrayEnabled: true, isTrayAvailable: true, qaMode: true),
            "QA 模式下绝不能最小化到托盘");
        AssertEx.False(WindowBoundsHelper.ShouldHideToTray(closeToTrayEnabled: false, isTrayAvailable: true, qaMode: false),
            "关闭 CloseToTray 时必须直接退出");
        AssertEx.True(WindowBoundsHelper.ShouldHideToTray(closeToTrayEnabled: true, isTrayAvailable: true, qaMode: false),
            "托盘可用且启用 CloseToTray 时应隐藏到托盘");

        if (!OperatingSystem.IsLinux())
        {
            AssertEx.False(await LinuxShell.IsTrayAvailableAsync(), "非 Linux 平台 LinuxShell.IsTrayAvailableAsync 应直接返回 false");
        }

        var linuxShellCode = File.ReadAllText(AvaloniaSourcePath(Path.Combine("Shell", "LinuxShell.cs")));
        AssertEx.True(linuxShellCode.Contains("org.kde.StatusNotifierWatcher", StringComparison.Ordinal), "LinuxShell 必须探测 org.kde.StatusNotifierWatcher");
        AssertEx.True(linuxShellCode.Contains("NameHasOwner", StringComparison.Ordinal), "LinuxShell 必须通过 DBus NameHasOwner 检查托盘可用性");

        var managementCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.Management.cs"));
        AssertEx.True(managementCode.Contains("LinuxShell.IsTrayAvailableAsync()", StringComparison.Ordinal), "InitializeTrayAsync 必须探测 Linux 托盘可用性");
        AssertEx.True(managementCode.Contains("SetTrayShutdownMode(false)", StringComparison.Ordinal), "无托盘时必须关闭显式托盘 ShutdownMode");

        var mainWindowCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml.cs"));
        AssertEx.True(mainWindowCode.Contains("args.CloseReason == WindowCloseReason.WindowClosing", StringComparison.Ordinal),
            "OnClosing 仅允许用户关闭窗口时隐藏到托盘，不得拦截应用/系统关闭");
        AssertEx.True(mainWindowCode.Contains("WindowBoundsHelper.ShouldHideToTray", StringComparison.Ordinal), "OnClosing 必须走 WindowBoundsHelper.ShouldHideToTray 守卫");
        AssertEx.True(mainWindowCode.Contains("_shutdownStarted", StringComparison.Ordinal) && mainWindowCode.Contains("_shutdownComplete", StringComparison.Ordinal),
            "OnClosing 必须维护 _shutdownStarted 与 _shutdownComplete 幂等状态机");
        AssertEx.True(mainWindowCode.Contains("await _viewModel.SaveWindowLayoutAsync(layout)", StringComparison.Ordinal),
            "退出时必须保存 WindowLayout");
        AssertEx.True(mainWindowCode.Contains("await _viewModel.ShutdownAsync()", StringComparison.Ordinal),
            "退出时必须等待异步回收所有 pi 进程");

        var appCode = File.ReadAllText(AvaloniaSourcePath("App.axaml.cs"));
        AssertEx.True(appCode.Contains("ShutdownMode.OnExplicitShutdown", StringComparison.Ordinal) &&
                      appCode.Contains("ShutdownMode.OnMainWindowClose", StringComparison.Ordinal),
            "App.axaml.cs 必须协同切换 ShutdownMode");
    }

    private static XElement FindElementByName(XDocument document, string localName, string name) =>
        document.Descendants().Single(element =>
            element.Name.LocalName == localName &&
            string.Equals(element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Name")?.Value, name, StringComparison.Ordinal));

    private static XElement FindKeyedTemplate(XDocument document, string localName, string key) =>
        document.Descendants().Single(element =>
            element.Name.LocalName == localName &&
            string.Equals(element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Key")?.Value, key, StringComparison.Ordinal));

    private static void AssertMenuHandlers(XElement container, string templateName, params string[] handlers)
    {
        var clickHandlers = container.Descendants()
            .Where(e => e.Name.LocalName == "MenuItem")
            .Select(e => e.Attribute("Click")?.Value)
            .Where(v => !string.IsNullOrEmpty(v))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            AssertEx.True(clickHandlers.Contains(handler), $"{templateName} 右键菜单必须包含处理器 {handler}");
        }
    }

    private static string AvaloniaSourcePath(string relativePath) =>
        Path.Combine(Path.GetFullPath(Environment.CurrentDirectory), "src", "PIHarness.Avalonia", relativePath);
}
