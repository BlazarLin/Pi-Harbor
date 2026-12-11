// Created: 2026-09-12
// Purpose: Markdown viewer that ships the Pi Harbor dark markdown style instead of the
//          auto-selected FluentTheme style (whose table/code colors are too light), and
//          throttles streaming markdown updates via MarkdownStreamThrottle.

using Avalonia;
using Avalonia.Threading;
using Markdown.Avalonia.Full;

namespace PIHarness.Avalonia.Presentation;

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

    private readonly MarkdownStreamThrottle _throttle = new();
    private readonly DispatcherTimer _throttleTimer;

    public HarborMarkdownScrollViewer()
    {
        MarkdownStyle = new HarborMarkdownStyle();
        _throttleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1, StreamThrottleMilliseconds)),
        };
        _throttleTimer.Tick += OnThrottleTimerTick;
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

    private void ApplyRenderedMarkdown(string rendered)
    {
        if (!string.Equals(Markdown, rendered, StringComparison.Ordinal))
        {
            Markdown = rendered;
        }
    }
}
