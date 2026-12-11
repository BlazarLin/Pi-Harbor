// Created: 2026-12-11
// Purpose: Cross-platform window geometry clamping, DPI-aware screen work-area restoration,
//          Wayland positioning guard, tray close policy, and hex color brush conversion.

using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using PIHarness.Core.Sessions;

namespace PIHarness.Avalonia.Presentation;

public readonly record struct WindowRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsValid =>
        double.IsFinite(X) &&
        double.IsFinite(Y) &&
        double.IsFinite(Width) &&
        double.IsFinite(Height) &&
        Width > 0 &&
        Height > 0;
}

public static class WindowBoundsHelper
{
    public const double DefaultMinWidth = 960;
    public const double DefaultMinHeight = 640;
    private const double DefaultWidth = 1280;
    private const double DefaultHeight = 820;

    public static bool ShouldHideToTray(bool closeToTrayEnabled, bool isTrayAvailable, bool qaMode = false) =>
        closeToTrayEnabled && isTrayAvailable && !qaMode;

    public static bool IsWaylandSession() =>
        IsWaylandSession(
            OperatingSystem.IsLinux(),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"));

    internal static bool IsWaylandSession(bool isLinux, string? waylandDisplay, string? xdgSessionType) =>
        isLinux &&
        (!string.IsNullOrWhiteSpace(waylandDisplay) ||
         string.Equals(xdgSessionType?.Trim(), "wayland", StringComparison.OrdinalIgnoreCase));

    public static WindowRect ClampToWorkAreas(
        WindowRect desired,
        IReadOnlyList<WindowRect> workAreas,
        WindowRect fallbackArea,
        double minWidth = DefaultMinWidth,
        double minHeight = DefaultMinHeight)
    {
        var safeMinWidth = double.IsFinite(minWidth) && minWidth > 0 ? minWidth : DefaultMinWidth;
        var safeMinHeight = double.IsFinite(minHeight) && minHeight > 0 ? minHeight : DefaultMinHeight;

        var validAreas = new List<WindowRect>();
        if (workAreas is not null)
        {
            foreach (var area in workAreas)
            {
                if (area.IsValid)
                {
                    validAreas.Add(area);
                }
            }
        }

        var safeFallback = fallbackArea.IsValid
            ? fallbackArea
            : validAreas.Count > 0
                ? validAreas[0]
                : new WindowRect(0, 0, Math.Max(DefaultWidth, safeMinWidth), Math.Max(DefaultHeight, safeMinHeight));

        var hasFinitePosition = double.IsFinite(desired.X) && double.IsFinite(desired.Y);
        var hasFiniteSize = double.IsFinite(desired.Width) && double.IsFinite(desired.Height) &&
                            desired.Width > 0 && desired.Height > 0;

        var rawWidth = hasFiniteSize ? desired.Width : DefaultWidth;
        var rawHeight = hasFiniteSize ? desired.Height : DefaultHeight;

        WindowRect? matchedArea = null;
        if (hasFinitePosition && validAreas.Count > 0)
        {
            var probeWidth = Math.Max(safeMinWidth, rawWidth);
            var probeHeight = Math.Max(safeMinHeight, rawHeight);
            var probeRight = desired.X + probeWidth;
            var probeBottom = desired.Y + probeHeight;

            var bestOverlap = 0d;
            foreach (var area in validAreas)
            {
                var overlapWidth = Math.Min(probeRight, area.Right) - Math.Max(desired.X, area.X);
                var overlapHeight = Math.Min(probeBottom, area.Bottom) - Math.Max(desired.Y, area.Y);
                if (overlapWidth <= 0 || overlapHeight <= 0)
                {
                    continue;
                }

                // Require a meaningful visible intersection so a nearly off-screen window resets cleanly.
                var minVisibleWidth = Math.Min(80d, probeWidth * 0.15);
                var minVisibleHeight = Math.Min(48d, probeHeight * 0.15);
                if (overlapWidth < minVisibleWidth || overlapHeight < minVisibleHeight)
                {
                    continue;
                }

                var overlapArea = overlapWidth * overlapHeight;
                if (overlapArea > bestOverlap)
                {
                    bestOverlap = overlapArea;
                    matchedArea = area;
                }
            }
        }

        var targetArea = matchedArea ?? safeFallback;
        var maxAllowedWidth = Math.Max(safeMinWidth, targetArea.Width);
        var maxAllowedHeight = Math.Max(safeMinHeight, targetArea.Height);
        var clampedWidth = Math.Clamp(rawWidth, safeMinWidth, maxAllowedWidth);
        var clampedHeight = Math.Clamp(rawHeight, safeMinHeight, maxAllowedHeight);

        double clampedX;
        double clampedY;
        if (matchedArea is not null)
        {
            var maxX = Math.Max(targetArea.X, targetArea.Right - clampedWidth);
            var maxY = Math.Max(targetArea.Y, targetArea.Bottom - clampedHeight);
            clampedX = Math.Clamp(desired.X, targetArea.X, maxX);
            clampedY = Math.Clamp(desired.Y, targetArea.Y, maxY);
        }
        else
        {
            clampedX = targetArea.X + Math.Max(0, (targetArea.Width - clampedWidth) / 2d);
            clampedY = targetArea.Y + Math.Max(0, (targetArea.Height - clampedHeight) / 2d);
        }

        return new WindowRect(clampedX, clampedY, clampedWidth, clampedHeight);
    }

    public static void ApplyRestoredLayout(Window window, WindowLayoutData? layout)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (layout is null)
        {
            return;
        }

        var minWidth = double.IsFinite(window.MinWidth) && window.MinWidth > 0 ? window.MinWidth : DefaultMinWidth;
        var minHeight = double.IsFinite(window.MinHeight) && window.MinHeight > 0 ? window.MinHeight : DefaultMinHeight;

        var workAreas = new List<WindowRect>();
        var screenEntries = new List<(WindowRect PhysicalArea, double Scaling)>();
        WindowRect fallbackArea = default;
        var fallbackScaling = window.DesktopScaling > 0 && double.IsFinite(window.DesktopScaling)
            ? window.DesktopScaling
            : 1.0;

        var screens = window.Screens;
        if (screens is not null)
        {
            foreach (var screen in screens.All)
            {
                var scaling = screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1.0;
                var workingArea = screen.WorkingArea;
                var physical = new WindowRect(
                    workingArea.X,
                    workingArea.Y,
                    workingArea.Width,
                    workingArea.Height);
                if (!physical.IsValid)
                {
                    continue;
                }

                workAreas.Add(physical);
                screenEntries.Add((physical, scaling));
                if (screen.IsPrimary || ReferenceEquals(screen, screens.Primary))
                {
                    fallbackArea = physical;
                    fallbackScaling = scaling;
                }
            }

            if (!fallbackArea.IsValid && screenEntries.Count > 0)
            {
                fallbackArea = screenEntries[0].PhysicalArea;
                fallbackScaling = screenEntries[0].Scaling;
            }
        }

        if (!fallbackArea.IsValid)
        {
            fallbackArea = new WindowRect(
                0,
                0,
                Math.Max(DefaultWidth, minWidth) * fallbackScaling,
                Math.Max(DefaultHeight, minHeight) * fallbackScaling);
        }

        var sourceScaling = ResolveScalingForPoint(screenEntries, layout.Left, layout.Top, fallbackScaling);
        var desiredPhysicalWidth = double.IsFinite(layout.Width) && layout.Width > 0
            ? layout.Width * sourceScaling
            : double.NaN;
        var desiredPhysicalHeight = double.IsFinite(layout.Height) && layout.Height > 0
            ? layout.Height * sourceScaling
            : double.NaN;

        var desired = new WindowRect(layout.Left, layout.Top, desiredPhysicalWidth, desiredPhysicalHeight);
        var clamped = ClampToWorkAreas(
            desired,
            workAreas,
            fallbackArea,
            minWidth * sourceScaling,
            minHeight * sourceScaling);

        var targetScaling = ResolveScalingForPoint(screenEntries, clamped.X, clamped.Y, sourceScaling);
        var logicalWidth = Math.Max(minWidth, clamped.Width / targetScaling);
        var logicalHeight = Math.Max(minHeight, clamped.Height / targetScaling);

        if (layout.Maximized)
        {
            window.Width = logicalWidth;
            window.Height = logicalHeight;
            window.WindowState = WindowState.Maximized;
            return;
        }

        window.WindowState = WindowState.Normal;
        window.Width = logicalWidth;
        window.Height = logicalHeight;

        if (!IsWaylandSession())
        {
            try
            {
                window.Position = new PixelPoint(
                    (int)Math.Round(clamped.X),
                    (int)Math.Round(clamped.Y));
            }
            catch (Exception error) when (error is InvalidOperationException or PlatformNotSupportedException)
            {
                // Some backends forbid programmatic window positioning.
            }
        }
    }

    public static WindowLayoutData CaptureLayout(Window window, double sidebarWidth)
    {
        ArgumentNullException.ThrowIfNull(window);

        var minWidth = double.IsFinite(window.MinWidth) && window.MinWidth > 0 ? window.MinWidth : DefaultMinWidth;
        var minHeight = double.IsFinite(window.MinHeight) && window.MinHeight > 0 ? window.MinHeight : DefaultMinHeight;

        var rawWidth = double.IsFinite(window.Width) && window.Width > 0 ? window.Width : window.Bounds.Width;
        var rawHeight = double.IsFinite(window.Height) && window.Height > 0 ? window.Height : window.Bounds.Height;
        var width = double.IsFinite(rawWidth) && rawWidth > 0 ? Math.Max(minWidth, rawWidth) : DefaultWidth;
        var height = double.IsFinite(rawHeight) && rawHeight > 0 ? Math.Max(minHeight, rawHeight) : DefaultHeight;

        double left = window.Position.X;
        double top = window.Position.Y;

        return new WindowLayoutData(
            double.IsFinite(left) ? left : 0,
            double.IsFinite(top) ? top : 0,
            width,
            height,
            window.WindowState == WindowState.Maximized,
            double.IsFinite(sidebarWidth) && sidebarWidth > 0 ? sidebarWidth : 300);
    }

    private static double ResolveScalingForPoint(
        IReadOnlyList<(WindowRect PhysicalArea, double Scaling)> screens,
        double x,
        double y,
        double fallbackScaling)
    {
        if (double.IsFinite(x) && double.IsFinite(y))
        {
            foreach (var (area, scaling) in screens)
            {
                if (x >= area.X && x < area.Right && y >= area.Y && y < area.Bottom)
                {
                    return scaling;
                }
            }
        }

        return fallbackScaling > 0 && double.IsFinite(fallbackScaling) ? fallbackScaling : 1.0;
    }
}

public sealed class HexColorBrushConverter : IValueConverter
{
    private static readonly IBrush FallbackBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x25, 0x2B));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text || string.IsNullOrWhiteSpace(text))
        {
            return FallbackBrush;
        }

        try
        {
            return Color.TryParse(text, out var color) ? new SolidColorBrush(color) : FallbackBrush;
        }
        catch (FormatException)
        {
            return FallbackBrush;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
