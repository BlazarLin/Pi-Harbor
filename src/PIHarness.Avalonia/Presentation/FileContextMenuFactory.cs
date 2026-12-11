// Created: 2026-12-11
// Purpose: Shared right-click ContextMenu and execution helpers for rendered output files
//          (both in Markdown message strips and in the right collapsible status inspector).

using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using PIHarness.App.Presentation;

namespace PIHarness.Avalonia.Presentation;

public static class FileContextMenuFactory
{
    public static ContextMenu CreateFileContextMenu(
        DetectedOutputFile file,
        Control ownerControl,
        Action<string>? onQuoteFile = null,
        Action<string>? onReportError = null)
    {
        var menu = new ContextMenu();

        var openDefault = new MenuItem { Header = "使用默认应用打开" };
        openDefault.Click += (_, _) => OpenWithDefault(file.FullPath, onReportError);

        var openWithMenu = new MenuItem { Header = "打开方式" };
        var apps = FileOpenLauncher.DiscoverOpenWithApps();
        foreach (var app in apps)
        {
            var appItem = new MenuItem { Header = $"{app.DisplayName}  ({app.Category})" };
            appItem.Click += (_, _) => OpenWithExecutable(app.ExecutablePath, file.FullPath, onReportError);
            openWithMenu.Items.Add(appItem);
        }

        if (apps.Count > 0)
        {
            openWithMenu.Items.Add(new Separator());
        }

        if (OperatingSystem.IsWindows())
        {
            var systemOpenAs = new MenuItem { Header = "系统“打开方式”对话框…" };
            systemOpenAs.Click += (_, _) => OpenSystemOpenWithDialog(file.FullPath, onReportError);
            openWithMenu.Items.Add(systemOpenAs);
        }

        var chooseOther = new MenuItem { Header = "选择其他程序…" };
        chooseOther.Click += async (_, _) => await OpenCustomChooserAsync(file.FullPath, apps, ownerControl, onReportError);
        openWithMenu.Items.Add(chooseOther);

        var revealItem = new MenuItem
        {
            Header = OperatingSystem.IsWindows() ? "在资源管理器中定位" : "在文件管理器中打开所在目录",
        };
        revealItem.Click += (_, _) => RevealInFolder(file.FullPath, onReportError);

        var copyFullPath = new MenuItem { Header = "复制完整路径" };
        copyFullPath.Click += async (_, _) => await CopyTextAsync(ownerControl, file.FullPath);

        var copyRelPath = new MenuItem { Header = "复制相对路径" };
        copyRelPath.Click += async (_, _) => await CopyTextAsync(ownerControl, file.RelativePath);

        menu.Items.Add(openDefault);
        menu.Items.Add(openWithMenu);
        menu.Items.Add(revealItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(copyFullPath);
        menu.Items.Add(copyRelPath);

        if (onQuoteFile is not null)
        {
            var quoteItem = new MenuItem { Header = "引用到输入框 (@)" };
            quoteItem.Click += (_, _) => onQuoteFile(file.FullPath);
            menu.Items.Add(quoteItem);
        }

        return menu;
    }

    public static void OpenWithDefault(string filePath, Action<string>? onReportError = null)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                onReportError?.Invoke($"文件不存在：{filePath}");
                return;
            }

            Process.Start(FileOpenLauncher.CreateDefaultOpenStartInfo(filePath));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or ArgumentException)
        {
            onReportError?.Invoke($"无法打开文件：{error.Message}");
        }
    }

    public static void RevealInFolder(string filePath, Action<string>? onReportError = null)
    {
        try
        {
            Process.Start(FileOpenLauncher.CreateRevealInFolderStartInfo(filePath));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or ArgumentException)
        {
            onReportError?.Invoke($"无法定位文件：{error.Message}");
        }
    }

    public static void OpenWithExecutable(string executablePath, string filePath, Action<string>? onReportError = null)
    {
        try
        {
            Process.Start(FileOpenLauncher.CreateOpenWithAppStartInfo(executablePath, filePath));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or ArgumentException)
        {
            onReportError?.Invoke($"无法使用 {Path.GetFileName(executablePath)} 打开文件：{error.Message}");
        }
    }

    public static void OpenSystemOpenWithDialog(string filePath, Action<string>? onReportError = null)
    {
        try
        {
            var startInfo = FileOpenLauncher.CreateSystemOpenWithStartInfo(filePath);
            if (startInfo is not null)
            {
                Process.Start(startInfo);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or ArgumentException)
        {
            onReportError?.Invoke($"无法打开系统打开方式对话框：{error.Message}");
        }
    }

    private static async Task OpenCustomChooserAsync(
        string filePath,
        IReadOnlyList<FileOpenAppOption> apps,
        Control ownerControl,
        Action<string>? onReportError)
    {
        try
        {
            var dialog = new OpenWithDialogWindow(filePath, apps);
            bool? confirmed;
            if (TopLevel.GetTopLevel(ownerControl) is Window owner)
            {
                confirmed = await dialog.ShowDialog<bool?>(owner);
            }
            else
            {
                dialog.Show();
                return;
            }

            if (confirmed == true && !string.IsNullOrWhiteSpace(dialog.SelectedExecutable))
            {
                OpenWithExecutable(dialog.SelectedExecutable, filePath, onReportError);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException)
        {
            onReportError?.Invoke($"打开方式选择失败：{error.Message}");
        }
    }

    private static async Task CopyTextAsync(Control anchor, string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(anchor)?.Clipboard;
            if (clipboard is not null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(text));
                await clipboard.SetDataAsync(transfer);
            }
        }
        catch (Exception)
        {
        }
    }
}
