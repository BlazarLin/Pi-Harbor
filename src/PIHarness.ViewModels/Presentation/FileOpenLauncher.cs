// Created: 2026-12-11
// Purpose: Cross-platform local file launch helpers for Windows and Ubuntu/Linux:
//          default OS open, reveal in file manager, Windows OpenAs dialog, and discovered
//          application launchers for the right-click "打开方式" menu.

using System.Diagnostics;
using System.IO;

namespace PIHarness.App.Presentation;

public sealed record FileOpenAppOption(
    string DisplayName,
    string ExecutablePath,
    string Category);

public static class FileOpenLauncher
{
    public static ProcessStartInfo CreateDefaultOpenStartInfo(string filePath) =>
        CreateDefaultOpenStartInfo(filePath, OperatingSystem.IsWindows());

    internal static ProcessStartInfo CreateDefaultOpenStartInfo(string filePath, bool isWindows)
    {
        var fullPath = ValidateLocalFilePath(filePath);
        if (isWindows)
        {
            return new ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true,
            };
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "xdg-open",
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(fullPath);
        return startInfo;
    }

    public static ProcessStartInfo CreateRevealInFolderStartInfo(string filePath) =>
        CreateRevealInFolderStartInfo(filePath, OperatingSystem.IsWindows());

    internal static ProcessStartInfo CreateRevealInFolderStartInfo(string filePath, bool isWindows)
    {
        var fullPath = ValidateLocalFilePath(filePath);
        if (isWindows)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("/select," + fullPath);
            return startInfo;
        }

        var parentDir = Path.GetDirectoryName(fullPath) ?? fullPath;
        var linuxInfo = new ProcessStartInfo
        {
            FileName = "xdg-open",
            UseShellExecute = false,
        };
        linuxInfo.ArgumentList.Add(parentDir);
        return linuxInfo;
    }

    public static ProcessStartInfo? CreateSystemOpenWithStartInfo(string filePath) =>
        CreateSystemOpenWithStartInfo(filePath, OperatingSystem.IsWindows());

    internal static ProcessStartInfo? CreateSystemOpenWithStartInfo(string filePath, bool isWindows)
    {
        var fullPath = ValidateLocalFilePath(filePath);
        if (!isWindows)
        {
            return null;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "rundll32.exe",
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("shell32.dll,OpenAs_RunDLL");
        startInfo.ArgumentList.Add(fullPath);
        return startInfo;
    }

    public static ProcessStartInfo CreateOpenWithAppStartInfo(string executablePath, string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var fullPath = ValidateLocalFilePath(filePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath.Trim(),
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add(fullPath);
        return startInfo;
    }

    public static IReadOnlyList<FileOpenAppOption> DiscoverOpenWithApps() =>
        DiscoverOpenWithApps(OperatingSystem.IsWindows());

    internal static IReadOnlyList<FileOpenAppOption> DiscoverOpenWithApps(
        bool isWindows,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? findInPath = null)
    {
        var exists = fileExists ?? File.Exists;
        var resolvePath = findInPath ?? (cmd => FindExecutableInPath(cmd, isWindows, exists));
        var results = new List<FileOpenAppOption>();
        var seen = new HashSet<string>(isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        void TryAdd(string displayName, string category, params string[] candidates)
        {
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                string? resolved = null;
                if (Path.IsPathFullyQualified(candidate))
                {
                    if (exists(candidate))
                    {
                        resolved = candidate;
                    }
                }
                else
                {
                    resolved = resolvePath(candidate);
                }

                if (!string.IsNullOrWhiteSpace(resolved) && seen.Add(resolved))
                {
                    results.Add(new FileOpenAppOption(displayName, resolved, category));
                    return;
                }
            }
        }

        if (isWindows)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);

            TryAdd("Visual Studio Code", "编辑器",
                "code.cmd",
                "code",
                Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe"),
                Path.Combine(programFiles, "Microsoft VS Code", "Code.exe"));
            TryAdd("Cursor", "编辑器",
                "cursor.cmd",
                "cursor",
                Path.Combine(localAppData, "Programs", "cursor", "Cursor.exe"));
            TryAdd("Antigravity", "编辑器",
                "antigravity.cmd",
                "antigravity",
                Path.Combine(localAppData, "Programs", "Antigravity", "Antigravity.exe"));
            TryAdd("Notepad++", "编辑器",
                Path.Combine(programFiles, "Notepad++", "notepad++.exe"));
            TryAdd("记事本 (Notepad)", "文本",
                Path.Combine(systemDir, "notepad.exe"),
                "notepad.exe");
            TryAdd("Microsoft Edge", "浏览器",
                Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"));
        }
        else
        {
            TryAdd("Visual Studio Code", "编辑器", "code");
            TryAdd("Cursor", "编辑器", "cursor");
            TryAdd("Antigravity", "编辑器", "antigravity");
            TryAdd("GNOME 文本编辑器", "文本", "gnome-text-editor", "gedit");
            TryAdd("Kate", "编辑器", "kate");
            TryAdd("LibreOffice", "办公", "libreoffice");
            TryAdd("Firefox", "浏览器", "firefox");
            TryAdd("Chromium / Chrome", "浏览器", "google-chrome", "chromium", "chromium-browser");
        }

        return results;
    }

    private static string ValidateLocalFilePath(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (filePath.StartsWith(@"\\", StringComparison.Ordinal) || filePath.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("拒绝打开 UNC 共享路径。", nameof(filePath));
        }

        var fullPath = Path.GetFullPath(filePath);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new ArgumentException("拒绝打开 UNC 共享路径。", nameof(filePath));
        }

        return fullPath;
    }

    private static string? FindExecutableInPath(string command, bool isWindows, Func<string, bool> exists)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        var separator = isWindows ? ';' : ':';
        var extensions = isWindows && string.IsNullOrEmpty(Path.GetExtension(command))
            ? new[] { ".exe", ".cmd", ".bat" }
            : new[] { string.Empty };

        foreach (var rawDir in pathEnv.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, command + ext);
                if (exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
