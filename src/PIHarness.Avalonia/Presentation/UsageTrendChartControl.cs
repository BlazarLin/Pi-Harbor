// Created: 2026-12-12
// Purpose: Interactive GPU-rendered historical usage rate & token trend curve (Hourly / Daily /
//          Monthly / Yearly) for the Overview dashboard with M-unit Y-axis, area gradient,
//          smooth Bezier curve, and pointer hover crosshair + tooltip readout.

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;

namespace PIHarness.Avalonia.Presentation;

public sealed class UsageTrendChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<UsageTrendPointViewModel>?> PointsProperty =
        AvaloniaProperty.Register<UsageTrendChartControl, IReadOnlyList<UsageTrendPointViewModel>?>(nameof(Points));

    private static readonly Color IndigoColor = Color.Parse("#6E7BFF");
    private static readonly Color CyanColor = Color.Parse("#38BDF8");
    private static readonly Color GridLineColor = Color.Parse("#252A36");
    private static readonly Color MutedLabelColor = Color.Parse("#667085");
    private static readonly Color TooltipBgColor = Color.Parse("#1C212D");
    private static readonly Color TooltipBorderColor = Color.Parse("#3B4563");
    private static readonly Color PrimaryTextColor = Color.Parse("#EDF0F7");
    private static readonly Color SecondaryTextColor = Color.Parse("#98A2B3");

    private int _hoveredIndex = -1;

    public UsageTrendChartControl()
    {
        MinHeight = 200;
        Height = 216;
        ClipToBounds = true;
    }

    public IReadOnlyList<UsageTrendPointViewModel>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PointsProperty)
        {
            _hoveredIndex = -1;
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var points = Points;
        if (points is null || points.Count == 0)
        {
            return;
        }

        const double padLeft = 58;
        const double padRight = 18;
        var plotW = Math.Max(1, Bounds.Width - padLeft - padRight);
        var pos = e.GetPosition(this);
        var ratio = Math.Clamp((pos.X - padLeft) / plotW, 0, 1);
        var idx = points.Count == 1 ? 0 : (int)Math.Round(ratio * (points.Count - 1));
        if (idx != _hoveredIndex)
        {
            _hoveredIndex = idx;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoveredIndex != -1)
        {
            _hoveredIndex = -1;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width < 80 || height < 80)
        {
            return;
        }

        const double padLeft = 58;
        const double padRight = 18;
        const double padTop = 18;
        const double padBottom = 28;
        var plotW = Math.Max(1, width - padLeft - padRight);
        var plotH = Math.Max(1, height - padTop - padBottom);

        var points = Points;
        if (points is null || points.Count == 0)
        {
            DrawEmptyMessage(context, width, height);
            return;
        }

        var peakTokens = points.Max(p => p.Tokens);
        var yMax = Math.Max(1L, peakTokens);
        var typeface = new Typeface("Segoe UI, Microsoft YaHei UI, Noto Sans SC, Inter");
        var labelBrush = new SolidColorBrush(MutedLabelColor);
        var gridPen = new Pen(new SolidColorBrush(GridLineColor), 1, new DashStyle([3, 3], 0));

        // Horizontal reference gridlines (0%, 50%, 100%)
        for (var step = 0; step <= 2; step++)
        {
            var fraction = step / 2.0;
            var y = padTop + plotH * (1.0 - fraction);
            context.DrawLine(gridPen, new Point(padLeft, y), new Point(padLeft + plotW, y));

            var tickTokens = (long)Math.Round(yMax * fraction);
            var yText = peakTokens == 0 && step > 0
                ? $"{(int)(fraction * 100)}%"
                : TokenUnitFormatter.FormatCompactMillions(tickTokens);
            var ft = new FormattedText(yText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, labelBrush);
            context.DrawText(ft, new Point(Math.Max(2, padLeft - ft.Width - 8), y - ft.Height / 2.0));
        }

        // Compute screen coordinates
        var coords = new Point[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var x = points.Count == 1
                ? padLeft + plotW / 2.0
                : padLeft + plotW * i / (points.Count - 1);
            var normY = peakTokens > 0 ? (double)points[i].Tokens / yMax : 0.0;
            var y = padTop + plotH * (1.0 - normY);
            coords[i] = new Point(x, y);
        }

        // Draw area fill under smooth Bezier curve
        if (coords.Length >= 2)
        {
            var areaGeom = BuildSmoothCurveGeometry(coords, closeToBottomY: padTop + plotH);
            var areaBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(115, IndigoColor.R, IndigoColor.G, IndigoColor.B), 0),
                    new GradientStop(Color.FromArgb(45, CyanColor.R, CyanColor.G, CyanColor.B), 0.6),
                    new GradientStop(Color.FromArgb(0, IndigoColor.R, IndigoColor.G, IndigoColor.B), 1),
                ],
            };
            context.DrawGeometry(areaBrush, null, areaGeom);

            var lineGeom = BuildSmoothCurveGeometry(coords, closeToBottomY: null);
            var lineBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(IndigoColor, 0),
                    new GradientStop(CyanColor, 1),
                ],
            };
            context.DrawGeometry(null, new Pen(lineBrush, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), lineGeom);
        }

        // Draw subtle data dots for non-zero points
        var dotFill = new SolidColorBrush(CyanColor);
        var dotBorder = new Pen(new SolidColorBrush(Color.Parse("#0D0F14")), 1.4);
        for (var i = 0; i < coords.Length; i++)
        {
            if (points[i].Tokens > 0 || coords.Length <= 12)
            {
                var r = i == _hoveredIndex ? 4.5 : 2.8;
                context.DrawEllipse(dotFill, dotBorder, coords[i], r, r);
            }
        }

        // Draw X-axis labels (intelligently thinned so they never overlap)
        var maxLabels = Math.Max(4, (int)(plotW / 62));
        var labelStride = Math.Max(1, (int)Math.Ceiling((double)points.Count / maxLabels));
        for (var i = 0; i < points.Count; i++)
        {
            if (i != 0 && i != points.Count - 1 && i % labelStride != 0)
            {
                continue;
            }

            // Avoid crowding the final label against the previous one
            if (i != points.Count - 1 && (points.Count - 1 - i) < labelStride / 2.0)
            {
                continue;
            }

            var ft = new FormattedText(points[i].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, labelBrush);
            var lx = Math.Clamp(coords[i].X - ft.Width / 2.0, padLeft, width - padRight - ft.Width);
            context.DrawText(ft, new Point(lx, padTop + plotH + 7));
        }

        // Hover crosshair + floating tooltip
        if (_hoveredIndex >= 0 && _hoveredIndex < points.Count)
        {
            var pt = coords[_hoveredIndex];
            var item = points[_hoveredIndex];
            var guidePen = new Pen(new SolidColorBrush(Color.FromArgb(140, CyanColor.R, CyanColor.G, CyanColor.B)), 1, new DashStyle([3, 3], 0));
            context.DrawLine(guidePen, new Point(pt.X, padTop), new Point(pt.X, padTop + plotH));

            var halo = new SolidColorBrush(Color.FromArgb(80, CyanColor.R, CyanColor.G, CyanColor.B));
            context.DrawEllipse(halo, null, pt, 9, 9);
            context.DrawEllipse(new SolidColorBrush(Colors.White), new Pen(new SolidColorBrush(IndigoColor), 2), pt, 4.5, 4.5);

            var line1 = new FormattedText(item.FullLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11.5, new SolidColorBrush(PrimaryTextColor));
            var line2 = new FormattedText($"用量：{item.TokensMillionsText} ({item.Tokens:N0} tok)", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, new SolidColorBrush(CyanColor));
            var line3 = new FormattedText($"使用率：{item.UsageRatePercent:F0}% · {item.Replies} 次回复", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, new SolidColorBrush(SecondaryTextColor));

            var boxW = Math.Max(line1.Width, Math.Max(line2.Width, line3.Width)) + 20;
            var boxH = line1.Height + line2.Height + line3.Height + 18;
            var boxX = pt.X + 12 + boxW <= width - 6 ? pt.X + 12 : Math.Max(padLeft + 4, pt.X - boxW - 12);
            var boxY = Math.Clamp(pt.Y - boxH / 2.0, padTop, padTop + plotH - boxH);

            var rect = new Rect(boxX, boxY, boxW, boxH);
            context.DrawRectangle(new SolidColorBrush(TooltipBgColor), new Pen(new SolidColorBrush(TooltipBorderColor), 1), rect, 8, 8);
            context.DrawText(line1, new Point(boxX + 10, boxY + 6));
            context.DrawText(line2, new Point(boxX + 10, boxY + 8 + line1.Height));
            context.DrawText(line3, new Point(boxX + 10, boxY + 10 + line1.Height + line2.Height));
        }
    }

    private static StreamGeometry BuildSmoothCurveGeometry(Point[] pts, double? closeToBottomY)
    {
        var geom = new StreamGeometry();
        using var ctx = geom.Open();
        ctx.BeginFigure(pts[0], isFilled: closeToBottomY.HasValue);

        for (var i = 0; i < pts.Length - 1; i++)
        {
            var p0 = pts[i];
            var p1 = pts[i + 1];
            var midX = (p0.X + p1.X) / 2.0;
            ctx.CubicBezierTo(new Point(midX, p0.Y), new Point(midX, p1.Y), p1);
        }

        if (closeToBottomY.HasValue)
        {
            ctx.LineTo(new Point(pts[^1].X, closeToBottomY.Value));
            ctx.LineTo(new Point(pts[0].X, closeToBottomY.Value));
            ctx.EndFigure(true);
        }
        else
        {
            ctx.EndFigure(false);
        }

        return geom;
    }

    private static void DrawEmptyMessage(DrawingContext context, double width, double height)
    {
        var ft = new FormattedText(
            "暂无历史用量数据",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI, Microsoft YaHei UI, Noto Sans SC, Inter"),
            12.5,
            new SolidColorBrush(MutedLabelColor));
        context.DrawText(ft, new Point((width - ft.Width) / 2.0, (height - ft.Height) / 2.0));
    }
}
