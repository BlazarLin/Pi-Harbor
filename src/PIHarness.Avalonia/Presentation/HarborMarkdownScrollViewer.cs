// Created: 2026-09-12
// Purpose: Markdown viewer that ships the Pi Harbor dark markdown style instead of the
//          auto-selected FluentTheme style (whose table/code colors are too light),
//          throttles streaming markdown updates via MarkdownStreamThrottle, sanitizes
//          markdown images (preventing silent remote fetches / UNC access), provides a
//          safe local image preview strip with zoom modal, and injects idempotent copy
//          buttons on rendered code blocks.

using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using ColorTextBlock.Avalonia;
using Markdown.Avalonia.Full;
using Markdown.Avalonia.Utils;
using PIHarness.App.Presentation;
using Bitmap = Avalonia.Media.Imaging.Bitmap;

namespace PIHarness.Avalonia.Presentation;

public sealed record SanitizedMarkdownResult(
    string SanitizedMarkdown,
    IReadOnlyList<string> LocalImagePaths,
    IReadOnlyList<string> RemoteImageUrls);

public class HarborMarkdownScrollViewer : MarkdownScrollViewer
{
    public static readonly StyledProperty<string?> SourceMarkdownProperty =
        AvaloniaProperty.Register<HarborMarkdownScrollViewer, string?>(nameof(SourceMarkdown));

    public static readonly StyledProperty<bool> IsStreamingProperty =
        AvaloniaProperty.Register<HarborMarkdownScrollViewer, bool>(nameof(IsStreaming));

    public static readonly StyledProperty<string?> BaseDirectoryProperty =
        AvaloniaProperty.Register<HarborMarkdownScrollViewer, string?>(nameof(BaseDirectory));

    public static readonly StyledProperty<int> StreamThrottleMillisecondsProperty =
        AvaloniaProperty.Register<HarborMarkdownScrollViewer, int>(nameof(StreamThrottleMilliseconds), 80);

    private const int MaxPreviewImages = 8;
    private const int MaxOutputFiles = 8;
    private const long MaxPreviewBytes = 10 * 1024 * 1024;
    private const string CodeBlockHostClass = "harbor-code-copy-host";
    private const string CodeCopyButtonClass = "harbor-code-copy";
    private const string MarkdownHostClass = "harbor-md-host";
    private const string ImageStripClass = "harbor-image-strip";
    private const string FileStripClass = "harbor-file-strip";

    private static readonly IBrush CopyButtonBackground = new SolidColorBrush(Color.Parse("#1C212D"));
    private static readonly IBrush CopyButtonBorder = new SolidColorBrush(Color.Parse("#32394A"));
    private static readonly IBrush MutedChipTextBrush = new SolidColorBrush(Color.Parse("#98A2B3"));
    private static readonly IBrush FileCardBackground = new SolidColorBrush(Color.Parse("#161A23"));
    private static readonly IBrush FileCardBorder = new SolidColorBrush(Color.Parse("#252A36"));
    private static readonly IBrush FileBadgeBackground = new SolidColorBrush(Color.Parse("#242B49"));
    private static readonly IBrush FileBadgeForeground = new SolidColorBrush(Color.Parse("#8590FF"));
    private static readonly IBrush FileTitleForeground = new SolidColorBrush(Color.Parse("#EDF0F7"));

    private readonly MarkdownStreamThrottle _throttle = new();
    private readonly DispatcherTimer _throttleTimer;
    private IReadOnlyList<string> _currentLocalImages = [];
    private IReadOnlyList<string> _currentRemoteImages = [];
    private IReadOnlyList<DetectedOutputFile> _currentOutputFiles = [];
    private bool _postRenderScheduled;

    public HarborMarkdownScrollViewer()
    {
        SelectionEnabled = true;
        MarkdownStyle = new HarborMarkdownStyle();
        Plugins.PathResolver = new HarborSafePathResolver();
        _throttleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1, StreamThrottleMilliseconds)),
        };
        _throttleTimer.Tick += OnThrottleTimerTick;
        LayoutUpdated += OnViewerLayoutUpdated;
    }

    public string? SourceMarkdown
    {
        get => GetValue(SourceMarkdownProperty);
        set => SetValue(SourceMarkdownProperty, value);
    }

    public bool IsStreaming
    {
        get => GetValue(IsStreamingProperty);
        set => SetValue(IsStreamingProperty, value);
    }

    public string? BaseDirectory
    {
        get => GetValue(BaseDirectoryProperty);
        set => SetValue(BaseDirectoryProperty, value);
    }

    public int StreamThrottleMilliseconds
    {
        get => GetValue(StreamThrottleMillisecondsProperty);
        set => SetValue(StreamThrottleMillisecondsProperty, value);
    }

    public static SanitizedMarkdownResult SanitizeMarkdownAndExtractImages(string? markdown, string? baseDirectory)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return new SanitizedMarkdownResult(string.Empty, [], []);
        }

        var localImages = new List<string>();
        var seenLocal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remoteImages = new List<string>();
        var seenRemote = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = markdown.ReplaceLineEndings("\n");
        var lines = normalized.Split('\n');
        var builder = new StringBuilder(normalized.Length);
        var proseBuilder = new StringBuilder();
        var hasOutput = false;
        var hasProse = false;

        char? fenceChar = null;
        var fenceLength = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (fenceChar is null)
            {
                if (TryMatchOpeningFence(line, out var lineFenceChar, out var lineFenceLen))
                {
                    if (hasProse)
                    {
                        FlushProseBlock(
                            proseBuilder,
                            builder,
                            ref hasOutput,
                            baseDirectory,
                            localImages,
                            seenLocal,
                            remoteImages,
                            seenRemote);
                        hasProse = false;
                    }

                    if (hasOutput)
                    {
                        builder.Append('\n');
                    }

                    builder.Append(line);
                    hasOutput = true;
                    fenceChar = lineFenceChar;
                    fenceLength = lineFenceLen;
                    continue;
                }

                if (hasProse)
                {
                    proseBuilder.Append('\n');
                }
                else
                {
                    hasProse = true;
                }

                proseBuilder.Append(line);
                continue;
            }

            if (hasOutput)
            {
                builder.Append('\n');
            }

            builder.Append(line);
            hasOutput = true;
            if (IsClosingFence(line, fenceChar.Value, fenceLength))
            {
                fenceChar = null;
                fenceLength = 0;
            }
        }

        if (hasProse)
        {
            FlushProseBlock(
                proseBuilder,
                builder,
                ref hasOutput,
                baseDirectory,
                localImages,
                seenLocal,
                remoteImages,
                seenRemote);
        }

        return new SanitizedMarkdownResult(builder.ToString(), localImages, remoteImages);
    }

    public static string NormalizeCodeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.ReplaceLineEndings("\n").TrimEnd('\n');
    }

    public static string ExtractCodeBlockText(Control codeBlockContainer)
    {
        ArgumentNullException.ThrowIfNull(codeBlockContainer);

        foreach (var editor in codeBlockContainer.GetVisualDescendants().OfType<TextEditor>())
        {
            if (!string.IsNullOrEmpty(editor.Text))
            {
                return NormalizeCodeText(editor.Text);
            }
        }

        foreach (var selectable in codeBlockContainer.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            if (selectable.FindAncestorOfType<Button>(includeSelf: true) is not null)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(selectable.Text))
            {
                return NormalizeCodeText(selectable.Text);
            }
        }

        foreach (var textBlock in codeBlockContainer.GetVisualDescendants().OfType<TextBlock>())
        {
            if (textBlock.FindAncestorOfType<Button>(includeSelf: true) is not null ||
                textBlock.FindAncestorOfType<Label>(includeSelf: true) is not null)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(textBlock.Text))
            {
                return NormalizeCodeText(textBlock.Text);
            }
        }

        return string.Empty;
    }

    private static bool TryMatchOpeningFence(string line, out char fenceChar, out int fenceLength)
    {
        fenceChar = '\0';
        fenceLength = 0;

        var indent = 0;
        while (indent < line.Length && line[indent] == ' ')
        {
            indent++;
        }

        if (indent > 3 || indent >= line.Length)
        {
            return false;
        }

        var ch = line[indent];
        if (ch != '`' && ch != '~')
        {
            return false;
        }

        var len = 0;
        while (indent + len < line.Length && line[indent + len] == ch)
        {
            len++;
        }

        if (len < 3)
        {
            return false;
        }

        // Backtick info strings cannot contain additional backticks per CommonMark.
        if (ch == '`' && line.AsSpan(indent + len).Contains('`'))
        {
            return false;
        }

        fenceChar = ch;
        fenceLength = len;
        return true;
    }

    private static bool IsClosingFence(string line, char openingFenceChar, int openingFenceLength)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ')
        {
            indent++;
        }

        if (indent > 3 || indent >= line.Length || line[indent] != openingFenceChar)
        {
            return false;
        }

        var len = 0;
        while (indent + len < line.Length && line[indent + len] == openingFenceChar)
        {
            len++;
        }

        if (len < openingFenceLength)
        {
            return false;
        }

        // Closing fences cannot have an info string (only optional spaces or tabs).
        foreach (var ch in line.AsSpan(indent + len))
        {
            if (ch != ' ' && ch != '\t')
            {
                return false;
            }
        }

        return true;
    }

    private static void FlushProseBlock(
        StringBuilder proseBuilder,
        StringBuilder output,
        ref bool hasOutput,
        string? baseDirectory,
        List<string> localImages,
        HashSet<string> seenLocal,
        List<string> remoteImages,
        HashSet<string> seenRemote)
    {
        if (hasOutput)
        {
            output.Append('\n');
        }

        output.Append(RewriteProseImagesOutsideInlineCode(
            proseBuilder.ToString(),
            baseDirectory,
            localImages,
            seenLocal,
            remoteImages,
            seenRemote));
        hasOutput = true;
        proseBuilder.Clear();
    }

    private static string RewriteProseImagesOutsideInlineCode(
        string prose,
        string? baseDirectory,
        List<string> localImages,
        HashSet<string> seenLocal,
        List<string> remoteImages,
        HashSet<string> seenRemote)
    {
        if (!prose.Contains("![", StringComparison.Ordinal))
        {
            return prose;
        }

        var builder = new StringBuilder(prose.Length);
        var index = 0;

        while (index < prose.Length)
        {
            if (prose[index] == '\\' && index + 1 < prose.Length)
            {
                builder.Append(prose, index, 2);
                index += 2;
                continue;
            }

            if (prose[index] == '`' && !IsIndentedLinePrefix(prose, index))
            {
                var tickCount = 0;
                while (index + tickCount < prose.Length && prose[index + tickCount] == '`')
                {
                    tickCount++;
                }

                var closing = FindClosingBackticks(prose, index + tickCount, tickCount);
                if (closing >= 0)
                {
                    var spanEnd = closing + tickCount;
                    builder.Append(prose, index, spanEnd - index);
                    index = spanEnd;
                    continue;
                }

                builder.Append(prose, index, tickCount);
                index += tickCount;
                continue;
            }

            if (prose[index] == '!' &&
                index + 1 < prose.Length &&
                prose[index + 1] == '[' &&
                TryParseMarkdownImage(prose, index, out var alt, out var rawContent, out var endExclusive))
            {
                var rawTarget = ExtractImageTarget(rawContent);
                var resolved = MarkdownImageReference.ResolveImagePath(rawTarget, baseDirectory ?? string.Empty);
                var trimmedAlt = alt.Trim();
                if (resolved is null)
                {
                    var label = string.IsNullOrWhiteSpace(trimmedAlt) ? rawTarget : trimmedAlt;
                    builder.Append($"[已拦截图片：{SanitizeLabel(label)}]");
                }
                else if (resolved.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         resolved.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (seenRemote.Add(resolved))
                    {
                        remoteImages.Add(resolved);
                    }

                    var label = string.IsNullOrWhiteSpace(trimmedAlt) ? resolved : trimmedAlt;
                    var safeUrl = resolved
                        .Replace("!", "%21", StringComparison.Ordinal)
                        .Replace("[", "%5B", StringComparison.Ordinal)
                        .Replace("]", "%5D", StringComparison.Ordinal)
                        .Replace("(", "%28", StringComparison.Ordinal)
                        .Replace(")", "%29", StringComparison.Ordinal)
                        .Replace("<", "%3C", StringComparison.Ordinal)
                        .Replace(">", "%3E", StringComparison.Ordinal);
                    builder.Append($"[🌐 远程图片（点击在浏览器打开）：{SanitizeLabel(label)}]({safeUrl})");
                }
                else
                {
                    if (seenLocal.Add(resolved))
                    {
                        localImages.Add(resolved);
                    }

                    var fileLabel = string.IsNullOrWhiteSpace(trimmedAlt) ? Path.GetFileName(resolved) : trimmedAlt;
                    builder.Append($"[🖼 本地图片预览：{SanitizeLabel(fileLabel)}]");
                }

                index = endExclusive;
                continue;
            }

            builder.Append(prose[index]);
            index++;
        }

        return builder.ToString();
    }

    private static bool TryParseMarkdownImage(
        string text,
        int startIndex,
        out string alt,
        out string rawContent,
        out int endExclusive)
    {
        alt = string.Empty;
        rawContent = string.Empty;
        endExclusive = startIndex;

        var bracketDepth = 1;
        var closeBracket = -1;
        var i = startIndex + 2;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }

            if (text[i] == '`')
            {
                var tickCount = 0;
                while (i + tickCount < text.Length && text[i + tickCount] == '`')
                {
                    tickCount++;
                }

                var closingTicks = FindClosingBackticks(text, i + tickCount, tickCount);
                i = closingTicks >= 0 ? closingTicks + tickCount : i + tickCount;
                continue;
            }

            if (IsBlankLineAt(text, i))
            {
                return false;
            }

            if (text[i] == '[')
            {
                bracketDepth++;
            }
            else if (text[i] == ']')
            {
                bracketDepth--;
                if (bracketDepth == 0)
                {
                    closeBracket = i;
                    break;
                }
            }

            i++;
        }

        if (closeBracket < 0 || closeBracket + 1 >= text.Length || text[closeBracket + 1] != '(')
        {
            return false;
        }

        var j = closeBracket + 2;
        while (j < text.Length && char.IsWhiteSpace(text[j]))
        {
            if (IsBlankLineAt(text, j))
            {
                return false;
            }

            j++;
        }

        if (j >= text.Length)
        {
            return false;
        }

        var closeParen = -1;
        if (text[j] == '<')
        {
            var k = j + 1;
            var angleClosed = false;
            while (k < text.Length)
            {
                if (text[k] == '\\' && k + 1 < text.Length)
                {
                    k += 2;
                    continue;
                }

                if (text[k] == '\n' || text[k] == '<')
                {
                    return false;
                }

                if (text[k] == '>')
                {
                    angleClosed = true;
                    k++;
                    break;
                }

                k++;
            }

            if (!angleClosed)
            {
                return false;
            }

            while (k < text.Length && char.IsWhiteSpace(text[k]))
            {
                if (IsBlankLineAt(text, k))
                {
                    return false;
                }

                k++;
            }

            if (k < text.Length && text[k] is '"' or '\'' or '(')
            {
                if (!TrySkipOptionalTitle(text, ref k))
                {
                    return false;
                }

                while (k < text.Length && char.IsWhiteSpace(text[k]))
                {
                    if (IsBlankLineAt(text, k))
                    {
                        return false;
                    }

                    k++;
                }
            }

            if (k >= text.Length || text[k] != ')')
            {
                return false;
            }

            closeParen = k;
        }
        else
        {
            var parenDepth = 1;
            var k = j;
            while (k < text.Length)
            {
                if (text[k] == '\\' && k + 1 < text.Length)
                {
                    k += 2;
                    continue;
                }

                if (IsBlankLineAt(text, k))
                {
                    return false;
                }

                if (char.IsWhiteSpace(text[k]))
                {
                    var afterSpace = k;
                    while (afterSpace < text.Length && char.IsWhiteSpace(text[afterSpace]))
                    {
                        if (IsBlankLineAt(text, afterSpace))
                        {
                            return false;
                        }

                        afterSpace++;
                    }

                    if (afterSpace < text.Length && text[afterSpace] is '"' or '\'')
                    {
                        k = afterSpace;
                        if (!TrySkipOptionalTitle(text, ref k))
                        {
                            return false;
                        }

                        continue;
                    }

                    k = afterSpace;
                    continue;
                }

                if (text[k] == '(')
                {
                    parenDepth++;
                }
                else if (text[k] == ')')
                {
                    parenDepth--;
                    if (parenDepth == 0)
                    {
                        closeParen = k;
                        break;
                    }
                }

                k++;
            }
        }

        if (closeParen < 0)
        {
            return false;
        }

        alt = text[(startIndex + 2)..closeBracket];
        rawContent = text[(closeBracket + 2)..closeParen];
        endExclusive = closeParen + 1;
        return true;
    }

    private static bool TrySkipOptionalTitle(string text, ref int index)
    {
        if (index >= text.Length)
        {
            return false;
        }

        var open = text[index];
        var close = open == '(' ? ')' : open;
        var i = index + 1;
        var depth = 1;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }

            if (IsBlankLineAt(text, i))
            {
                return false;
            }

            if (open == '(' && text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == close)
            {
                depth--;
                if (depth == 0)
                {
                    index = i + 1;
                    return true;
                }
            }

            i++;
        }

        return false;
    }

    private static bool IsBlankLineAt(string text, int index)
    {
        if (index >= text.Length || text[index] != '\n')
        {
            return false;
        }

        var i = index + 1;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
        {
            i++;
        }

        return i < text.Length && text[i] == '\n';
    }

    private static bool IsIndentedLinePrefix(string text, int index)
    {
        var lineStart = index > 0 ? text.LastIndexOf('\n', index - 1) + 1 : 0;
        var columns = 0;
        for (var i = lineStart; i < index; i++)
        {
            if (text[i] == ' ')
            {
                columns++;
            }
            else if (text[i] == '\t')
            {
                columns += 4;
            }
            else
            {
                return false;
            }
        }

        return columns >= 4;
    }

    private static int FindClosingBackticks(string text, int searchFrom, int tickCount)
    {
        var i = searchFrom;
        while (i < text.Length)
        {
            if (text[i] != '`')
            {
                i++;
                continue;
            }

            var count = 0;
            while (i + count < text.Length && text[i + count] == '`')
            {
                count++;
            }

            if (count == tickCount)
            {
                return i;
            }

            i += count;
        }

        return -1;
    }

    private static string ExtractImageTarget(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('<'))
        {
            var closeIndex = FindUnescapedChar(trimmed, '>', 1);
            return closeIndex > 0 ? trimmed[..(closeIndex + 1)] : trimmed;
        }

        // Strip optional Markdown image title: ![alt](path/to/img.png "title")
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                var rest = trimmed[i..].TrimStart();
                if (rest.StartsWith('"') || rest.StartsWith('\'') || rest.StartsWith('('))
                {
                    return trimmed[..i];
                }
            }
        }

        return trimmed;
    }

    private static int FindUnescapedChar(string text, char target, int startIndex)
    {
        var i = startIndex;
        while (i < text.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }

            if (text[i] == target)
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    private static string SanitizeLabel(string value)
    {
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var builder = new StringBuilder(singleLine.Length);
        foreach (var ch in singleLine)
        {
            if (ch is '\\' or '[' or ']' or '(' or ')' or '!' or '<' or '>')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == StreamThrottleMillisecondsProperty)
        {
            var milliseconds = Math.Max(0, StreamThrottleMilliseconds);
            _throttle.ThrottleWindow = TimeSpan.FromMilliseconds(milliseconds);
            _throttleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds));
        }
        else if (change.Property == SourceMarkdownProperty || change.Property == IsStreamingProperty)
        {
            ApplyMarkdownUpdate();
        }
        else if (change.Property == BaseDirectoryProperty)
        {
            var current = _throttle.LastRenderedMarkdown ?? SourceMarkdown;
            if (!string.IsNullOrEmpty(current))
            {
                ApplyRenderedMarkdown(current);
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_throttle.HasPending)
        {
            if (IsStreaming)
            {
                _throttleTimer.Start();
            }
            else if (_throttle.Flush(DateTimeOffset.UtcNow) is { } flushed)
            {
                ApplyRenderedMarkdown(flushed);
            }
        }

        SchedulePostRenderEnhancements();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _throttleTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void ApplyMarkdownUpdate()
    {
        var isStreaming = IsStreaming;
        var rendered = _throttle.Update(SourceMarkdown, isStreaming, DateTimeOffset.UtcNow);
        if (rendered is not null)
        {
            if (!isStreaming)
            {
                _throttleTimer.Stop();
            }

            ApplyRenderedMarkdown(rendered);
            return;
        }

        if (!_throttleTimer.IsEnabled)
        {
            _throttleTimer.Start();
        }
    }

    private void OnThrottleTimerTick(object? sender, EventArgs args)
    {
        if (_throttle.Flush(DateTimeOffset.UtcNow) is { } flushed)
        {
            ApplyRenderedMarkdown(flushed);
        }

        if (!_throttle.HasPending || !IsStreaming)
        {
            _throttleTimer.Stop();
        }
    }

    public string GetSelectedText()
    {
        var parts = new List<string>();
        foreach (var editor in this.GetVisualDescendants().OfType<TextEditor>())
        {
            if (!string.IsNullOrWhiteSpace(editor.SelectedText))
            {
                parts.Add(editor.SelectedText);
            }
        }

        foreach (var ctext in this.GetVisualDescendants().OfType<CTextBlock>())
        {
            try
            {
                var selected = ctext.GetSelectedText();
                if (!string.IsNullOrWhiteSpace(selected))
                {
                    parts.Add(selected);
                }
            }
            catch (Exception)
            {
            }
        }

        foreach (var selectable in this.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            if (!string.IsNullOrWhiteSpace(selectable.SelectedText))
            {
                parts.Add(selectable.SelectedText);
            }
        }

        return string.Join("\n", parts).Trim();
    }

    private void ApplyRenderedMarkdown(string rendered)
    {
        var sanitized = SanitizeMarkdownAndExtractImages(rendered, BaseDirectory);
        var formattedMarkdown = MarkdownMathFormatter.Format(sanitized.SanitizedMarkdown);
        var detectedFiles = OutputFileDetector.DetectFiles(rendered, BaseDirectory, includeImages: false, maxCount: MaxOutputFiles);
        var imagesChanged = !_currentLocalImages.SequenceEqual(sanitized.LocalImagePaths, StringComparer.Ordinal) ||
                            !_currentRemoteImages.SequenceEqual(sanitized.RemoteImageUrls, StringComparer.Ordinal);
        var filesChanged = !_currentOutputFiles.Select(f => f.FullPath)
            .SequenceEqual(detectedFiles.Select(f => f.FullPath), StringComparer.Ordinal);
        _currentLocalImages = sanitized.LocalImagePaths;
        _currentRemoteImages = sanitized.RemoteImageUrls;
        _currentOutputFiles = detectedFiles;

        var markdownChanged = !string.Equals(Markdown, formattedMarkdown, StringComparison.Ordinal);
        if (markdownChanged)
        {
            Markdown = formattedMarkdown;
        }

        if (markdownChanged || imagesChanged || filesChanged)
        {
            SchedulePostRenderEnhancements();
        }
    }

    private void OnViewerLayoutUpdated(object? sender, EventArgs args)
    {
        if (HasUnenhancedContent())
        {
            SchedulePostRenderEnhancements();
        }
    }

    private bool HasUnenhancedContent()
    {
        foreach (var border in this.GetVisualDescendants().OfType<Border>())
        {
            if (border.Classes.Contains("CodeBlock") &&
                !border.Classes.Contains(CodeBlockHostClass) &&
                border.Child is not null)
            {
                return true;
            }
        }

        if ((_currentLocalImages.Count > 0 || _currentOutputFiles.Count > 0) &&
            this.GetVisualChildren().OfType<ScrollViewer>().FirstOrDefault() is { Content: Control content } &&
            !content.Classes.Contains(MarkdownHostClass))
        {
            return true;
        }

        return false;
    }

    private void SchedulePostRenderEnhancements()
    {
        if (_postRenderScheduled)
        {
            return;
        }

        _postRenderScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _postRenderScheduled = false;
            ApplyPostRenderEnhancements();
        }, DispatcherPriority.Loaded);
    }

    private void ApplyPostRenderEnhancements()
    {
        InjectCodeBlockCopyButtons();
        EnsureAttachmentStrips();
    }

    private void InjectCodeBlockCopyButtons()
    {
        foreach (var border in this.GetVisualDescendants().OfType<Border>().ToArray())
        {
            if (!border.Classes.Contains("CodeBlock") || border.Classes.Contains(CodeBlockHostClass))
            {
                continue;
            }

            if (border.Child is not { } existingChild)
            {
                continue;
            }

            border.Classes.Add(CodeBlockHostClass);

            // Hide built-in CodePad copy button so only our consistent localized button renders.
            foreach (var builtInCopy in border.GetVisualDescendants().OfType<Button>())
            {
                if (builtInCopy.Classes.Contains("CopyButton") && !builtInCopy.Classes.Contains(CodeCopyButtonClass))
                {
                    builtInCopy.IsVisible = false;
                }
            }

            var copyButton = new Button
            {
                Content = "复制",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 2, 0),
                Padding = new Thickness(8, 3),
                FontSize = 11,
                Background = CopyButtonBackground,
                BorderBrush = CopyButtonBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            copyButton.Classes.Add("flat");
            copyButton.Classes.Add(CodeCopyButtonClass);
            ToolTip.SetTip(copyButton, "复制代码块");

            copyButton.Click += async (_, _) =>
            {
                try
                {
                    var codeText = ExtractCodeBlockText(border);
                    var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                    if (clipboard is not null)
                    {
                        var transfer = new DataTransfer();
                        transfer.Add(DataTransferItem.CreateText(codeText));
                        await clipboard.SetDataAsync(transfer);
                    }

                    copyButton.Content = "已复制";
                    await Task.Delay(1500);
                    copyButton.Content = "复制";
                }
                catch (Exception)
                {
                    copyButton.Content = "复制";
                }
            };

            foreach (var editor in border.GetVisualDescendants().OfType<TextEditor>())
            {
                AttachCodeEditorContextMenu(editor, border);
            }

            border.Child = null;
            var hostGrid = new Grid();
            hostGrid.Children.Add(existingChild);
            hostGrid.Children.Add(copyButton);
            border.Child = hostGrid;
        }
    }

    private void AttachCodeEditorContextMenu(TextEditor editor, Border codeBorder)
    {
        var quoteSelected = new MenuItem { Header = "引用选中内容到输入框" };
        quoteSelected.Click += (_, _) =>
        {
            var text = string.IsNullOrWhiteSpace(editor.SelectedText) ? ExtractCodeBlockText(codeBorder) : editor.SelectedText;
            if (!string.IsNullOrWhiteSpace(text) && TopLevel.GetTopLevel(this) is MainWindow mainWindow)
            {
                mainWindow.QuoteSelectedTextToComposer(text);
            }
        };

        var copySelected = new MenuItem { Header = "复制选中内容" };
        copySelected.Click += async (_, _) =>
        {
            var text = string.IsNullOrWhiteSpace(editor.SelectedText) ? ExtractCodeBlockText(codeBorder) : editor.SelectedText;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (!string.IsNullOrWhiteSpace(text) && clipboard is not null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(text));
                await clipboard.SetDataAsync(transfer);
            }
        };

        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            var hasSelection = !string.IsNullOrWhiteSpace(editor.SelectedText);
            quoteSelected.Header = hasSelection ? "引用选中内容到输入框" : "引用代码块到输入框";
            copySelected.Header = hasSelection ? "复制选中内容" : "复制代码块";
        };
        menu.Items.Add(quoteSelected);
        menu.Items.Add(copySelected);
        editor.ContextMenu = menu;
    }

    private sealed record AttachmentStripState(
        IReadOnlyList<string> LocalImages,
        IReadOnlyList<string> OutputFiles);

    private void EnsureAttachmentStrips()
    {
        var viewer = this.GetVisualChildren().OfType<ScrollViewer>().FirstOrDefault();
        if (viewer?.Content is not Control content)
        {
            return;
        }

        var hasAttachments = _currentLocalImages.Count > 0 || _currentOutputFiles.Count > 0;
        var outputPaths = _currentOutputFiles.Select(f => f.FullPath).ToArray();
        if (!hasAttachments)
        {
            if (content is StackPanel existingHost && existingHost.Classes.Contains(MarkdownHostClass))
            {
                RemoveStrip(existingHost, ImageStripClass);
                RemoveStrip(existingHost, FileStripClass);
                existingHost.Tag = null;
            }

            return;
        }

        if (content is StackPanel host && host.Classes.Contains(MarkdownHostClass))
        {
            if (host.Tag is AttachmentStripState state &&
                state.LocalImages.SequenceEqual(_currentLocalImages, StringComparer.Ordinal) &&
                state.OutputFiles.SequenceEqual(outputPaths, StringComparer.Ordinal))
            {
                return;
            }

            RemoveStrip(host, ImageStripClass);
            RemoveStrip(host, FileStripClass);
            host.Tag = new AttachmentStripState(_currentLocalImages, outputPaths);
            if (_currentLocalImages.Count > 0)
            {
                host.Children.Add(BuildLocalImageStrip(_currentLocalImages));
            }

            if (_currentOutputFiles.Count > 0)
            {
                host.Children.Add(BuildOutputFileStrip(_currentOutputFiles));
            }

            return;
        }

        viewer.Content = null;
        var wrapper = new StackPanel { Tag = new AttachmentStripState(_currentLocalImages, outputPaths) };
        wrapper.Classes.Add(MarkdownHostClass);
        wrapper.Children.Add(content);
        if (_currentLocalImages.Count > 0)
        {
            wrapper.Children.Add(BuildLocalImageStrip(_currentLocalImages));
        }

        if (_currentOutputFiles.Count > 0)
        {
            wrapper.Children.Add(BuildOutputFileStrip(_currentOutputFiles));
        }

        viewer.Content = wrapper;
    }

    private static void RemoveStrip(StackPanel host, string cssClass)
    {
        var existing = host.Children.FirstOrDefault(c => c.Classes.Contains(cssClass));
        if (existing is not null)
        {
            host.Children.Remove(existing);
        }
    }

    private Control BuildOutputFileStrip(IReadOnlyList<DetectedOutputFile> files)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
        wrap.Classes.Add(FileStripClass);

        foreach (var file in files)
        {
            wrap.Children.Add(BuildOutputFileCard(file));
        }

        return wrap;
    }

    private Control BuildOutputFileCard(DetectedOutputFile file)
    {
        var badge = new Border
        {
            Background = FileBadgeBackground,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = file.BadgeText,
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                Foreground = FileBadgeForeground,
            },
        };

        var infoStack = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = file.DisplayName,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = FileTitleForeground,
                    MaxWidth = 220,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = $"{file.RelativePath} · {file.SizeText}",
                    FontSize = 10.5,
                    Foreground = MutedChipTextBrush,
                    MaxWidth = 220,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { badge, infoStack },
        };

        var button = new Button
        {
            Content = row,
            Padding = new Thickness(9, 6),
            Margin = new Thickness(0, 0, 8, 6),
            Background = FileCardBackground,
            BorderBrush = FileCardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        button.Classes.Add("output-file-card");
        ToolTip.SetTip(button, $"左键默认打开 · 右键选择打开方式\n{file.FullPath}");

        button.Click += (_, _) => FileContextMenuFactory.OpenWithDefault(file.FullPath, ReportFileError);
        button.ContextMenu = FileContextMenuFactory.CreateFileContextMenu(
            file,
            button,
            onQuoteFile: QuoteFileInMainWindow,
            onReportError: ReportFileError);

        return button;
    }

    private void QuoteFileInMainWindow(string fullPath)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
        {
            mainWindow.InsertDetectedFileReference(fullPath);
        }
    }

    private void ReportFileError(string message)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
        {
            mainWindow.ReportShellError(message);
        }
    }

    private Control BuildLocalImageStrip(IReadOnlyList<string> paths)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
        wrap.Classes.Add(ImageStripClass);

        var count = 0;
        foreach (var path in paths)
        {
            if (++count > MaxPreviewImages)
            {
                break;
            }

            wrap.Children.Add(BuildLocalImageCard(path));
        }

        return wrap;
    }

    private Control BuildLocalImageCard(string path)
    {
        var button = new Button
        {
            Padding = new Thickness(4),
            Margin = new Thickness(0, 0, 8, 6),
        };
        button.Classes.Add("flat");
        ToolTip.SetTip(button, $"点击放大图片\n{path}");

        var fileName = Path.GetFileName(path);
        var loaded = TryLoadThumbnail(path);
        if (loaded is null)
        {
            button.Content = new TextBlock
            {
                Text = $"🖼 图片不可用：{fileName}",
                FontSize = 11,
                Foreground = MutedChipTextBrush,
                Margin = new Thickness(4, 2),
            };
            button.IsEnabled = false;
            return button;
        }

        button.Content = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new Image
                {
                    Source = loaded,
                    MaxWidth = 220,
                    MaxHeight = 140,
                    Stretch = Stretch.Uniform,
                },
                new TextBlock
                {
                    Text = fileName,
                    FontSize = 11,
                    MaxWidth = 220,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = MutedChipTextBrush,
                },
            },
        };

        button.Click += async (_, _) => await OpenZoomPreviewAsync(path);
        var imageFile = new DetectedOutputFile(
            path,
            fileName,
            OutputFileDetector.FormatRelativePath(path, BaseDirectory),
            Path.GetExtension(path),
            "图片",
            TryGetFileSize(path),
            IsImage: true);
        button.ContextMenu = FileContextMenuFactory.CreateFileContextMenu(
            imageFile,
            button,
            onQuoteFile: QuoteFileInMainWindow,
            onReportError: ReportFileError);
        ToolTip.SetTip(button, $"左键点击放大 · 右键选择打开方式\n{path}");
        return button;
    }

    private static long TryGetFileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static Bitmap? TryLoadThumbnail(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxPreviewBytes)
            {
                return null;
            }

            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, 360);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task OpenZoomPreviewAsync(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxPreviewBytes)
            {
                return;
            }

            await using var stream = File.OpenRead(path);
            var fullBitmap = Bitmap.DecodeToWidth(stream, 1600);
            var preview = new Window
            {
                Title = path,
                Width = 900,
                Height = 650,
                Background = Brushes.Black,
                Content = new Image
                {
                    Source = fullBitmap,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(12),
                },
            };
            preview.KeyDown += (_, key) =>
            {
                if (key.Key == Key.Escape)
                {
                    preview.Close();
                }
            };

            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                await preview.ShowDialog(owner);
            }
            else
            {
                preview.Show();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
        }
    }

    private sealed class HarborSafePathResolver : IPathResolver
    {
        public string? AssetPathRoot { get; set; }
        public IEnumerable<string>? CallerAssemblyNames { get; set; }

        public Task<Stream?> ResolveImageResource(string relativeOrAbsolutePath) =>
            Task.FromResult<Stream?>(null);
    }
}
