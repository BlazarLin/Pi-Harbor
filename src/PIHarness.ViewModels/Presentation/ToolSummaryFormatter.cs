// Created: 2026-12-11
// Purpose: Format concise single-line tool execution headers and extract key arguments
//          across live RPC tool streams and historical session items.

using System.Text;
using System.Text.Json;

namespace PIHarness.App.Presentation;

public enum ToolExecutionPhase
{
    Planned,
    Running,
    Completed,
}

public static class ToolSummaryFormatter
{
    private const int MaxSummaryLength = 48;

    private static readonly string[] PriorityKeys =
    [
        "path",
        "file_path",
        "command",
        "pattern",
        "query",
        "url",
    ];

    public static string FormatHeader(
        string toolName,
        string? rawArgsOrCommand,
        ToolExecutionPhase phase,
        bool isError = false)
    {
        var name = string.IsNullOrWhiteSpace(toolName) ? "tool" : toolName.Trim();
        var summary = ExtractSummaryArg(rawArgsOrCommand);
        var suffix = string.IsNullOrEmpty(summary) ? string.Empty : $" — {summary}";

        return phase switch
        {
            ToolExecutionPhase.Planned => $"工具：{name}{suffix}",
            ToolExecutionPhase.Running => $"⚙ 正在执行：{name}{suffix}",
            ToolExecutionPhase.Completed => isError
                ? $"✕ 工具失败：{name}{suffix}"
                : $"✓ 工具完成：{name}{suffix}",
            _ => $"工具：{name}{suffix}",
        };
    }

    public static string ExtractSummaryArg(string? rawJsonOrText)
    {
        if (string.IsNullOrWhiteSpace(rawJsonOrText))
        {
            return string.Empty;
        }

        var trimmed = rawJsonOrText.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return string.Empty;
                }

                foreach (var key in PriorityKeys)
                {
                    if (TryGetStringPropertyIgnoreCase(document.RootElement, key, out var value))
                    {
                        var normalized = NormalizeSummary(value);
                        if (!string.IsNullOrEmpty(normalized))
                        {
                            return normalized;
                        }
                    }
                }

                return string.Empty;
            }
            catch (JsonException)
            {
                return string.Empty;
            }
        }

        return NormalizeSummary(trimmed);
    }

    private static bool TryGetStringPropertyIgnoreCase(JsonElement obj, string propertyName, out string value)
    {
        if (obj.TryGetProperty(propertyName, out var exact) && exact.ValueKind == JsonValueKind.String)
        {
            value = exact.GetString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(value);
        }

        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                value = property.Value.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return true;
                }
            }
        }

        value = string.Empty;
        return false;
    }

    private static string NormalizeSummary(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxSummaryLength + 8));
        var previousWasSpace = true;
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                previousWasSpace = false;
            }
        }

        var normalized = builder.ToString().TrimEnd();
        if (normalized.Length <= MaxSummaryLength)
        {
            return normalized;
        }

        var cut = MaxSummaryLength - 1;
        if (cut > 0 && char.IsHighSurrogate(normalized[cut - 1]))
        {
            cut--;
        }

        return string.Concat(normalized.AsSpan(0, cut), "…");
    }
}
