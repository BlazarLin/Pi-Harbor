// Created: 2026-12-12
// Purpose: Format token totals in millions (M) as the default minimum unit for Overview KPIs,
//          heatmap tiles, and usage trend chart axes/tooltips.

using System.Globalization;

namespace PIHarness.App.Presentation;

public static class TokenUnitFormatter
{
    public static string FormatMillions(long tokens)
    {
        if (tokens <= 0)
        {
            return "0 M";
        }

        var millions = tokens / 1_000_000.0;
        if (tokens < 10_000)
        {
            return $"{millions.ToString("0.0000", CultureInfo.InvariantCulture)} M";
        }

        if (tokens < 1_000_000)
        {
            return $"{millions.ToString("0.00", CultureInfo.InvariantCulture)} M";
        }

        return $"{millions.ToString("#,##0.00", CultureInfo.InvariantCulture)} M";
    }

    public static string FormatCompactMillions(long tokens)
    {
        if (tokens <= 0)
        {
            return "0 M";
        }

        var millions = tokens / 1_000_000.0;
        if (tokens < 10_000)
        {
            return $"{millions.ToString("0.000#", CultureInfo.InvariantCulture)}M";
        }

        if (tokens < 1_000_000)
        {
            return $"{millions.ToString("0.00", CultureInfo.InvariantCulture)}M";
        }

        return $"{millions.ToString("0.00", CultureInfo.InvariantCulture)}M";
    }
}
