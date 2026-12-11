// Created: 2026-12-11
// Purpose: Detect existing local files referenced inside Markdown/text conversation outputs
//          (links, images, inline code paths, and plain file paths) while rejecting unsafe UNC
//          or remote targets, so the UI can render interactive file cards with Open With menus.

using System.IO;
using System.Text.RegularExpressions;

namespace PIHarness.App.Presentation;

public sealed record DetectedOutputFile(
    string FullPath,
    string DisplayName,
    string RelativePath,
    string Extension,
    string Category,
    long SizeBytes,
    bool IsImage)
{
    public string SizeText => FormatSize(SizeBytes);

    public string BadgeText =>
        string.IsNullOrWhiteSpace(Extension)
            ? "FILE"
            : Extension.TrimStart('.').ToUpperInvariant() is { Length: > 5 } ext
                ? ext[..5]
                : Extension.TrimStart('.').ToUpperInvariant();

    public static string FormatSize(long bytes)
    {
        if (bytes < 0)
        {
            return "—";
        }

        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:F1} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }
}

public static partial class OutputFileDetector
{
    private const int MaxDetectedFiles = 16;

    // Markdown links & images: [label](target) or ![alt](target)
    [GeneratedRegex(@"!?\[[^\]]*\]\((?<target><[^>\r\n]+>|[^)\r\n]+)\)", RegexOptions.Compiled)]
    private static partial Regex MarkdownLinkRegex();

    // Inline backtick code spans: `path/to/file.ext` or `path/to/file.ext:42`
    [GeneratedRegex(@"`(?<target>[^`\r\n]{2,260})`", RegexOptions.Compiled)]
    private static partial Regex InlineCodeRegex();

    // Quoted or bare local file paths with directory separator + extension
    [GeneratedRegex(@"(?<![A-Za-z0-9_/:])(?<target>(?:[A-Za-z]:[\\/]|(?:\.\.?[\\/])|/)?[\w.\-\u4e00-\u9fa5 ]+(?:[\\/][\w.\-\u4e00-\u9fa5 ]+)+\.[A-Za-z0-9]{1,10})(?::\d+(?:-\d+)?)?", RegexOptions.Compiled)]
    private static partial Regex PathTokenRegex();

    // Trailing line/anchor locator suffixes such as :12, :12-30, #L10, #L10-L20
    [GeneratedRegex(@"(?:#L\d+(?:-L?\d+)?|:\d+(?::\d+|-\d+)?)$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex LineSuffixRegex();

    public static IReadOnlyList<DetectedOutputFile> DetectFiles(
        string? text,
        string? baseDirectory,
        bool includeImages = true,
        int maxCount = MaxDetectedFiles)
    {
        if (string.IsNullOrWhiteSpace(text) || maxCount <= 0)
        {
            return [];
        }

        var results = new List<DetectedOutputFile>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var prose = StripFencedCodeBlocks(text);

        void TryCollect(string rawCandidate)
        {
            if (results.Count >= maxCount)
            {
                return;
            }

            if (!TryResolveExistingFile(rawCandidate, baseDirectory, out var fullPath))
            {
                return;
            }

            var isImage = MarkdownImageReference.IsPreviewImage(fullPath);
            if (!includeImages && isImage)
            {
                return;
            }

            if (!seen.Add(fullPath))
            {
                return;
            }

            long sizeBytes;
            try
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists)
                {
                    return;
                }

                sizeBytes = info.Length;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PathTooLongException)
            {
                return;
            }

            var displayName = Path.GetFileName(fullPath);
            var relativePath = FormatRelativePath(fullPath, baseDirectory);
            var extension = Path.GetExtension(fullPath);
            var category = ClassifyExtension(extension, isImage);

            results.Add(new DetectedOutputFile(
                fullPath,
                displayName,
                relativePath,
                extension,
                category,
                sizeBytes,
                isImage));
        }

        foreach (Match match in MarkdownLinkRegex().Matches(prose))
        {
            TryCollect(match.Groups["target"].Value);
        }

        foreach (Match match in InlineCodeRegex().Matches(prose))
        {
            TryCollect(match.Groups["target"].Value);
        }

        foreach (Match match in PathTokenRegex().Matches(prose))
        {
            TryCollect(match.Groups["target"].Value);
        }

        return results;
    }

    public static bool TryResolveExistingFile(string? raw, string? baseDirectory, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var candidate = raw.Trim().Trim('<', '>', '"', '\'');
        // Strip optional markdown link title after whitespace when not inside angle brackets.
        if (!raw.TrimStart().StartsWith('<') && candidate.Contains(" \"", StringComparison.Ordinal))
        {
            candidate = candidate[..candidate.IndexOf(" \"", StringComparison.Ordinal)].Trim();
        }

        candidate = candidate.TrimEnd('.', ',', ';', ')', ']', '。', '，', '；', '）');
        candidate = LineSuffixRegex().Replace(candidate, string.Empty);
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 260)
        {
            return false;
        }

        if (candidate.StartsWith('#') || candidate.StartsWith("\\\\", StringComparison.Ordinal) || candidate.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            if (uri.IsFile)
            {
                if (uri.IsUnc)
                {
                    return false;
                }

                candidate = uri.LocalPath;
            }
            else if (uri.Scheme.Length > 1)
            {
                // Reject http/https/mailto/javascript/etc., while allowing Windows drive letters like C:\...
                return false;
            }
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(candidate);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(decoded) ||
            decoded.StartsWith(@"\\", StringComparison.Ordinal) ||
            decoded.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        var isQualified = Path.IsPathFullyQualified(decoded);
        if (!isQualified && string.IsNullOrWhiteSpace(baseDirectory))
        {
            return false;
        }

        // Require either a path separator or a known file extension so plain prose words aren't probed.
        if (!decoded.Contains('/') && !decoded.Contains('\\') && string.IsNullOrEmpty(Path.GetExtension(decoded)))
        {
            return false;
        }

        try
        {
            var resolved = Path.GetFullPath(isQualified ? decoded : Path.Combine(baseDirectory!, decoded));
            if (resolved.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }

            if (!File.Exists(resolved))
            {
                return false;
            }

            fullPath = resolved;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string FormatRelativePath(string fullPath, string? baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            try
            {
                var fullBase = Path.GetFullPath(baseDirectory);
                var relative = Path.GetRelativePath(fullBase, fullPath);
                if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                {
                    return relative.Replace('\\', '/');
                }
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return fullPath;
    }

    private static string StripFencedCodeBlocks(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var result = new System.Text.StringBuilder(text.Length);
        char? fence = null;
        var fenceLen = 0;

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart(' ');
            var indent = line.Length - trimmed.Length;
            if (fence is null)
            {
                if (indent <= 3 && trimmed.Length >= 3 && (trimmed[0] == '`' || trimmed[0] == '~'))
                {
                    var ch = trimmed[0];
                    var count = 0;
                    while (count < trimmed.Length && trimmed[count] == ch)
                    {
                        count++;
                    }

                    if (count >= 3 && (ch != '`' || !trimmed.AsSpan(count).Contains('`')))
                    {
                        fence = ch;
                        fenceLen = count;
                        continue;
                    }
                }

                result.AppendLine(line);
            }
            else
            {
                if (indent <= 3 && trimmed.Length >= fenceLen && trimmed[0] == fence.Value)
                {
                    var count = 0;
                    while (count < trimmed.Length && trimmed[count] == fence.Value)
                    {
                        count++;
                    }

                    if (count >= fenceLen && trimmed.AsSpan(count).Trim().IsEmpty)
                    {
                        fence = null;
                        fenceLen = 0;
                    }
                }
            }
        }

        return result.ToString();
    }

    private static string ClassifyExtension(string extension, bool isImage)
    {
        if (isImage)
        {
            return "图片";
        }

        return extension.ToLowerInvariant() switch
        {
            ".cs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".py" or ".cpp" or ".c" or ".h" or ".hpp" or ".go" or ".rs" or ".java" or ".axaml" or ".xaml" or ".sh" or ".ps1" => "代码",
            ".md" or ".txt" or ".pdf" or ".doc" or ".docx" or ".rtf" or ".log" => "文档",
            ".json" or ".yaml" or ".yml" or ".xml" or ".toml" or ".ini" or ".csproj" or ".props" or ".csv" or ".jsonl" => "数据",
            ".html" or ".htm" or ".css" or ".svg" => "网页",
            ".zip" or ".tar" or ".gz" or ".7z" or ".deb" => "归档",
            _ => "文件",
        };
    }
}
