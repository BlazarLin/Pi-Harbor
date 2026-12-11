// Created: 2026-12-11
// Purpose: GPU-friendly custom Avalonia vector animation controls for model thinking and streaming:
//          ThinkingOrbControl (counter-rotating orbital neural core), ThinkingWaveBarControl
//          (harmonic gradient equalizer), and ThinkingShimmerRibbon (sweeping comet border).
//          All timers automatically halt when inactive or detached so idle CPU usage is zero.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace PIHarness.Avalonia.Presentation;

public sealed class ThinkingOrbControl : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ThinkingOrbControl, bool>(nameof(IsActive));

    private static readonly Color IndigoColor = Color.Parse("#6E7BFF");
    private static readonly Color CyanColor = Color.Parse("#38BDF8");
    private static readonly Color VioletColor = Color.Parse("#A78BFA");

    private readonly DispatcherTimer _timer;
    private double _phase;

    public ThinkingOrbControl()
    {
        Width = 24;
        Height = 24;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += OnTick;
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty)
        {
            SyncTimer();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void SyncTimer()
    {
        if (IsActive && IsVisible && VisualRoot is not null)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    private void OnTick(object? sender, EventArgs args)
    {
        _phase = (_phase + 0.085) % (Math.PI * 200);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 2)
        {
            return;
        }

        var cx = Bounds.Width / 2.0;
        var cy = Bounds.Height / 2.0;
        var center = new Point(cx, cy);
        var radius = size * 0.44;
        var pulse = 0.5 + 0.5 * Math.Sin(_phase * 1.4);

        // Ambient radial aura
        var haloBrush = new RadialGradientBrush
        {
            GradientStops =
            [
                new GradientStop(Color.FromArgb((byte)(70 + 50 * pulse), IndigoColor.R, IndigoColor.G, IndigoColor.B), 0),
                new GradientStop(Color.FromArgb((byte)(30 + 25 * pulse), CyanColor.R, CyanColor.G, CyanColor.B), 0.55),
                new GradientStop(Color.FromArgb(0, IndigoColor.R, IndigoColor.G, IndigoColor.B), 1),
            ],
        };
        context.DrawEllipse(haloBrush, null, center, radius * 1.18, radius * 1.18);

        // Outer subtle orbit track
        var trackPen = new Pen(new SolidColorBrush(Color.FromArgb(48, 148, 163, 184)), 1.0);
        context.DrawEllipse(null, trackPen, center, radius * 0.88, radius * 0.88);

        // Counter-rotating dual orbital arcs
        DrawOrbitArc(context, center, radius * 0.88, _phase * 1.35, 1.85, IndigoColor, 1.9);
        DrawOrbitArc(context, center, radius * 0.62, -_phase * 1.9 + 1.2, 2.05, CyanColor, 1.6);

        // Orbiting luminous satellite nodes with short trail
        DrawSatellite(context, center, radius * 0.88, _phase * 1.35 + 1.85, CyanColor, 2.2);
        DrawSatellite(context, center, radius * 0.62, -_phase * 1.9 + 3.25, VioletColor, 1.85);

        // Pulsing crystalline core
        var coreRadius = radius * (0.22 + 0.08 * pulse);
        var coreBrush = new RadialGradientBrush
        {
            GradientStops =
            [
                new GradientStop(Colors.White, 0),
                new GradientStop(CyanColor, 0.55),
                new GradientStop(IndigoColor, 1),
            ],
        };
        context.DrawEllipse(coreBrush, null, center, coreRadius, coreRadius);
    }

    private static void DrawOrbitArc(
        DrawingContext context,
        Point center,
        double radius,
        double startRad,
        double sweepRad,
        Color color,
        double thickness)
    {
        const int segments = 18;
        var step = sweepRad / segments;
        for (var i = 0; i < segments; i++)
        {
            var a0 = startRad + step * i;
            var a1 = startRad + step * (i + 1);
            var alpha = (byte)(35 + 215.0 * (i + 1) / segments);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), thickness, lineCap: PenLineCap.Round);
            var p0 = new Point(center.X + Math.Cos(a0) * radius, center.Y + Math.Sin(a0) * radius);
            var p1 = new Point(center.X + Math.Cos(a1) * radius, center.Y + Math.Sin(a1) * radius);
            context.DrawLine(pen, p0, p1);
        }
    }

    private static void DrawSatellite(DrawingContext context, Point center, double radius, double angleRad, Color color, double dotRadius)
    {
        var px = center.X + Math.Cos(angleRad) * radius;
        var py = center.Y + Math.Sin(angleRad) * radius;
        var glowBrush = new SolidColorBrush(Color.FromArgb(90, color.R, color.G, color.B));
        context.DrawEllipse(glowBrush, null, new Point(px, py), dotRadius * 1.9, dotRadius * 1.9);
        context.DrawEllipse(new SolidColorBrush(color), null, new Point(px, py), dotRadius, dotRadius);
    }
}

public sealed class ThinkingWaveBarControl : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ThinkingWaveBarControl, bool>(nameof(IsActive));

    private static readonly Color[] BarColors =
    [
        Color.Parse("#6E7BFF"),
        Color.Parse("#7C78FF"),
        Color.Parse("#8B74FA"),
        Color.Parse("#63A4FF"),
        Color.Parse("#38BDF8"),
        Color.Parse("#54C5F8"),
        Color.Parse("#8590FF"),
    ];

    private readonly DispatcherTimer _timer;
    private double _phase;

    public ThinkingWaveBarControl()
    {
        Width = 48;
        Height = 16;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += OnTick;
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty)
        {
            SyncTimer();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void SyncTimer()
    {
        if (IsActive && IsVisible && VisualRoot is not null)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    private void OnTick(object? sender, EventArgs args)
    {
        _phase = (_phase + 0.16) % (Math.PI * 200);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var count = BarColors.Length;
        var barWidth = 3.0;
        var gap = 4.0;
        var totalWidth = count * barWidth + (count - 1) * gap;
        var startX = Math.Max(0, (Bounds.Width - totalWidth) / 2.0);
        var maxH = Math.Max(4, Bounds.Height - 2);
        var midY = Bounds.Height / 2.0;

        for (var i = 0; i < count; i++)
        {
            var wave = IsActive
                ? 0.28 + 0.72 * Math.Pow(0.5 + 0.5 * Math.Sin(_phase - i * 0.62), 1.4)
                : 0.25;
            var h = Math.Max(3.0, maxH * wave);
            var rect = new Rect(startX + i * (barWidth + gap), midY - h / 2.0, barWidth, h);
            var color = BarColors[i];
            var brush = new SolidColorBrush(Color.FromArgb((byte)(IsActive ? 235 : 90), color.R, color.G, color.B));
            context.DrawRectangle(brush, null, rect, 1.5, 1.5);
        }
    }
}

public sealed class ThinkingShimmerRibbon : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ThinkingShimmerRibbon, bool>(nameof(IsActive));

    private readonly DispatcherTimer _timer;
    private double _progress;

    public ThinkingShimmerRibbon()
    {
        Height = 2;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += OnTick;
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty)
        {
            SyncTimer();
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void SyncTimer()
    {
        if (IsActive && IsVisible && VisualRoot is not null)
        {
            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    private void OnTick(object? sender, EventArgs args)
    {
        _progress = (_progress + 0.022) % 1.45;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 4 || Bounds.Height <= 0)
        {
            return;
        }

        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 110, 123, 255)), null, new Rect(0, 0, Bounds.Width, Bounds.Height));
        if (!IsActive)
        {
            return;
        }

        var cometWidth = Math.Max(80, Bounds.Width * 0.34);
        var x = (_progress - 0.25) * Bounds.Width;
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, 110, 123, 255), 0),
                new GradientStop(Color.FromArgb(220, 110, 123, 255), 0.35),
                new GradientStop(Color.FromArgb(255, 56, 189, 248), 0.72),
                new GradientStop(Color.FromArgb(0, 167, 139, 250), 1),
            ],
        };
        context.DrawRectangle(brush, null, new Rect(x, 0, cometWidth, Bounds.Height));
    }
}
