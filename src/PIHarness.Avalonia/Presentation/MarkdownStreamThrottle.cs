// Created: 2026-12-11
// Purpose: Pure .NET streaming markdown throttle state machine so high-frequency RPC deltas
//          coalesce inside a configurable window and finalize immediately on completion.

namespace PIHarness.Avalonia.Presentation;

public sealed class MarkdownStreamThrottle
{
    public static readonly TimeSpan DefaultThrottleWindow = TimeSpan.FromMilliseconds(80);

    private TimeSpan _throttleWindow;
    private DateTimeOffset _lastFlushAt;
    private bool _hasFlushed;

    public MarkdownStreamThrottle(TimeSpan? throttleWindow = null)
    {
        var resolved = throttleWindow ?? DefaultThrottleWindow;
        if (resolved < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(throttleWindow));
        }

        _throttleWindow = resolved;
    }

    public TimeSpan ThrottleWindow
    {
        get => _throttleWindow;
        set
        {
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _throttleWindow = value;
        }
    }

    public bool HasPending { get; private set; }

    public string? PendingMarkdown { get; private set; }

    public string? LastRenderedMarkdown { get; private set; }

    public string? Update(string? markdown, bool isStreaming, DateTimeOffset now)
    {
        var normalized = markdown ?? string.Empty;
        if (!isStreaming)
        {
            HasPending = false;
            PendingMarkdown = null;
            _hasFlushed = true;
            _lastFlushAt = now;
            LastRenderedMarkdown = normalized;
            return normalized;
        }

        var elapsed = now - _lastFlushAt;
        if (!_hasFlushed || elapsed >= _throttleWindow || elapsed < TimeSpan.Zero)
        {
            HasPending = false;
            PendingMarkdown = null;
            _hasFlushed = true;
            _lastFlushAt = now;
            LastRenderedMarkdown = normalized;
            return normalized;
        }

        HasPending = true;
        PendingMarkdown = normalized;
        return null;
    }

    public string? Flush(DateTimeOffset now)
    {
        if (!HasPending)
        {
            return null;
        }

        var rendered = PendingMarkdown ?? string.Empty;
        HasPending = false;
        PendingMarkdown = null;
        _hasFlushed = true;
        _lastFlushAt = now;
        LastRenderedMarkdown = rendered;
        return rendered;
    }

    public void Reset()
    {
        HasPending = false;
        PendingMarkdown = null;
        LastRenderedMarkdown = null;
        _hasFlushed = false;
        _lastFlushAt = default;
    }
}
