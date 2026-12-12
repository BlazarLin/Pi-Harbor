// Created: 2026-12-12
// Purpose: Convert LaTeX math expressions ($$...$$, \[...\], $...$, \(...\)) inside Markdown prose
//          into clean, readable Unicode mathematical notation for Markdown.Avalonia while leaving
//          fenced code blocks, inline code spans, and plain currency values ($100) untouched.

using System.Text;
using System.Text.RegularExpressions;

namespace PIHarness.App.Presentation;

public static partial class MarkdownMathFormatter
{
    private static readonly Dictionary<string, string> SymbolMap = new(StringComparer.Ordinal)
    {
        ["approx"] = "≈",
        ["times"] = "×",
        ["cdot"] = "·",
        ["div"] = "÷",
        ["pm"] = "±",
        ["mp"] = "∓",
        ["le"] = "≤",
        ["leq"] = "≤",
        ["ge"] = "≥",
        ["geq"] = "≥",
        ["ne"] = "≠",
        ["neq"] = "≠",
        ["equiv"] = "≡",
        ["sim"] = "∼",
        ["simeq"] = "≃",
        ["cong"] = "≅",
        ["propto"] = "∝",
        ["to"] = "→",
        ["rightarrow"] = "→",
        ["leftarrow"] = "←",
        ["leftrightarrow"] = "↔",
        ["Rightarrow"] = "⇒",
        ["Leftarrow"] = "⇐",
        ["Leftrightarrow"] = "⇔",
        ["iff"] = "⇔",
        ["infty"] = "∞",
        ["sum"] = "∑",
        ["prod"] = "∏",
        ["int"] = "∫",
        ["partial"] = "∂",
        ["nabla"] = "∇",
        ["forall"] = "∀",
        ["exists"] = "∃",
        ["in"] = "∈",
        ["notin"] = "∉",
        ["subset"] = "⊂",
        ["subseteq"] = "⊆",
        ["cup"] = "∪",
        ["cap"] = "∩",
        ["circ"] = "°",
        ["degree"] = "°",
        ["angle"] = "∠",
        ["perp"] = "⊥",
        ["parallel"] = "∥",
        ["ldots"] = "…",
        ["cdots"] = "⋯",
        ["dots"] = "…",
        ["alpha"] = "α",
        ["beta"] = "β",
        ["gamma"] = "γ",
        ["delta"] = "δ",
        ["epsilon"] = "ε",
        ["varepsilon"] = "ε",
        ["zeta"] = "ζ",
        ["eta"] = "η",
        ["theta"] = "θ",
        ["vartheta"] = "ϑ",
        ["iota"] = "ι",
        ["kappa"] = "κ",
        ["lambda"] = "λ",
        ["mu"] = "μ",
        ["nu"] = "ν",
        ["xi"] = "ξ",
        ["pi"] = "π",
        ["rho"] = "ρ",
        ["sigma"] = "σ",
        ["tau"] = "τ",
        ["upsilon"] = "υ",
        ["phi"] = "φ",
        ["varphi"] = "φ",
        ["chi"] = "χ",
        ["psi"] = "ψ",
        ["omega"] = "ω",
        ["Gamma"] = "Γ",
        ["Delta"] = "Δ",
        ["Theta"] = "Θ",
        ["Lambda"] = "Λ",
        ["Xi"] = "Ξ",
        ["Pi"] = "Π",
        ["Sigma"] = "Σ",
        ["Phi"] = "Φ",
        ["Psi"] = "Ψ",
        ["Omega"] = "Ω",
        ["sin"] = "sin",
        ["cos"] = "cos",
        ["tan"] = "tan",
        ["cot"] = "cot",
        ["sec"] = "sec",
        ["csc"] = "csc",
        ["arcsin"] = "arcsin",
        ["arccos"] = "arccos",
        ["arctan"] = "arctan",
        ["log"] = "log",
        ["ln"] = "ln",
        ["exp"] = "exp",
        ["min"] = "min",
        ["max"] = "max",
        ["lim"] = "lim",
        ["arg"] = "arg",
        ["det"] = "det",
        ["quad"] = "  ",
        ["qquad"] = "    ",
    };

    private static readonly Dictionary<char, char> SuperscriptMap = new()
    {
        ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴',
        ['5'] = '⁵', ['6'] = '⁶', ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹',
        ['+'] = '⁺', ['-'] = '⁻', ['='] = '⁼', ['('] = '⁽', [')'] = '⁾',
        ['n'] = 'ⁿ', ['i'] = 'ⁱ',
    };

    private static readonly Dictionary<char, char> SubscriptMap = new()
    {
        ['0'] = '₀', ['1'] = '₁', ['2'] = '₂', ['3'] = '₃', ['4'] = '₄',
        ['5'] = '₅', ['6'] = '₆', ['7'] = '₇', ['8'] = '₈', ['9'] = '₉',
        ['+'] = '₊', ['-'] = '₋', ['='] = '₌', ['('] = '₍', [')'] = '₎',
    };

    [GeneratedRegex(@"\\(?:begin|end)\{(?:aligned|align\*?|equation\*?|gather\*?|cases|matrix|pmatrix|bmatrix)\}", RegexOptions.Compiled)]
    private static partial Regex EnvironmentTagRegex();

    [GeneratedRegex(@"\\(?:left|right)\s*([()\[\]|.]|\\\{|\\\})", RegexOptions.Compiled)]
    private static partial Regex LeftRightRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();

    public static string Format(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown) ||
            (!markdown.Contains('$') && !markdown.Contains("\\(", StringComparison.Ordinal) && !markdown.Contains("\\[", StringComparison.Ordinal)))
        {
            return markdown ?? string.Empty;
        }

        var normalized = markdown.ReplaceLineEndings("\n");
        var lines = normalized.Split('\n');
        var output = new StringBuilder(normalized.Length + 64);
        var prose = new StringBuilder();
        var hasOutput = false;
        var hasProse = false;

        char? fenceChar = null;
        var fenceLen = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (fenceChar is null)
            {
                if (TryMatchOpeningFence(line, out var fc, out var fl))
                {
                    if (hasProse)
                    {
                        AppendWithNewline(output, FormatProse(prose.ToString()), ref hasOutput);
                        prose.Clear();
                        hasProse = false;
                    }

                    AppendWithNewline(output, line, ref hasOutput);
                    fenceChar = fc;
                    fenceLen = fl;
                    continue;
                }

                if (hasProse)
                {
                    prose.Append('\n');
                }
                else
                {
                    hasProse = true;
                }

                prose.Append(line);
            }
            else
            {
                AppendWithNewline(output, line, ref hasOutput);
                if (IsClosingFence(line, fenceChar.Value, fenceLen))
                {
                    fenceChar = null;
                    fenceLen = 0;
                }
            }
        }

        if (hasProse)
        {
            AppendWithNewline(output, FormatProse(prose.ToString()), ref hasOutput);
        }

        return output.ToString();
    }

    public static string RenderLatexExpression(string latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
        {
            return string.Empty;
        }

        var text = latex.Trim();
        text = EnvironmentTagRegex().Replace(text, string.Empty);
        text = LeftRightRegex().Replace(text, match =>
        {
            var delim = match.Groups[1].Value;
            return delim switch
            {
                "." => string.Empty,
                @"\{" => "{",
                @"\}" => "}",
                _ => delim,
            };
        });

        text = text.Replace(@"\\", "\n", StringComparison.Ordinal);
        text = text.Replace("&=", "=", StringComparison.Ordinal)
                   .Replace("&", " ", StringComparison.Ordinal);
        text = text.Replace(@"\,", " ", StringComparison.Ordinal)
                   .Replace(@"\;", " ", StringComparison.Ordinal)
                   .Replace(@"\:", " ", StringComparison.Ordinal)
                   .Replace(@"\!", string.Empty, StringComparison.Ordinal)
                   .Replace(@"\%", "%", StringComparison.Ordinal)
                   .Replace(@"\_", "_", StringComparison.Ordinal)
                   .Replace(@"\{", "{", StringComparison.Ordinal)
                   .Replace(@"\}", "}", StringComparison.Ordinal);

        // Expand \frac{a}{b}, \dfrac{a}{b}, \tfrac{a}{b} recursively.
        text = ReplaceBinaryCommand(text, ["frac", "dfrac", "tfrac"], (num, den) =>
        {
            var n = RenderLatexExpression(num).Trim();
            var d = RenderLatexExpression(den).Trim();
            var numStr = NeedsParensInFraction(n) ? $"({n})" : n;
            var denStr = NeedsParensInFraction(d) ? $"({d})" : d;
            return $"{numStr} / {denStr}";
        });

        // Expand \sqrt[n]{x} and \sqrt{x}.
        text = ReplaceSqrt(text);

        // Expand \text{...}, \mathrm{...}, \mathbf{...}, \mathit{...}, \operatorname{...}, \textbf{...}.
        text = ReplaceUnaryCommand(text, ["text", "mathrm", "mathbf", "mathit", "mathsf", "mathtt", "operatorname", "textbf", "textit", "displaystyle"], inner => inner);

        // Expand named symbols like \approx, \alpha, \times.
        text = ReplaceNamedSymbols(text);

        // Expand ^{...} / ^x and _{...} / _x.
        text = ReplaceScripts(text);

        // Clean stray grouping braces left over from LaTeX expressions like {21839}.
        text = text.Replace("{", string.Empty, StringComparison.Ordinal)
                   .Replace("}", string.Empty, StringComparison.Ordinal);

        var formattedLines = text
            .Split('\n')
            .Select(line => MultiSpaceRegex().Replace(line.Trim(), " "))
            .Where(line => !string.IsNullOrWhiteSpace(line));

        return string.Join("\n", formattedLines);
    }

    private static string FormatProse(string prose)
    {
        var sb = new StringBuilder(prose.Length + 32);
        var i = 0;
        var len = prose.Length;

        while (i < len)
        {
            // Preserve inline backtick code spans untouched.
            if (prose[i] == '`')
            {
                var tickCount = 0;
                while (i + tickCount < len && prose[i + tickCount] == '`')
                {
                    tickCount++;
                }

                var closeIdx = FindClosingBackticks(prose, i + tickCount, tickCount);
                if (closeIdx >= 0)
                {
                    sb.Append(prose, i, closeIdx + tickCount - i);
                    i = closeIdx + tickCount;
                    continue;
                }

                sb.Append(prose, i, tickCount);
                i += tickCount;
                continue;
            }

            // Escaped dollar \$ -> literal $.
            if (prose[i] == '\\' && i + 1 < len && prose[i + 1] == '$')
            {
                sb.Append("\\$");
                i += 2;
                continue;
            }

            // Display math: $$ ... $$
            if (prose[i] == '$' && i + 1 < len && prose[i + 1] == '$')
            {
                var closeIdx = FindClosingToken(prose, i + 2, "$$");
                if (closeIdx >= 0)
                {
                    var expr = prose.Substring(i + 2, closeIdx - (i + 2));
                    AppendDisplayMath(sb, expr);
                    i = closeIdx + 2;
                    continue;
                }
            }

            // Display math: \[ ... \]
            if (prose[i] == '\\' && i + 1 < len && prose[i + 1] == '[')
            {
                var closeIdx = FindClosingToken(prose, i + 2, @"\]");
                if (closeIdx >= 0)
                {
                    var expr = prose.Substring(i + 2, closeIdx - (i + 2));
                    AppendDisplayMath(sb, expr);
                    i = closeIdx + 2;
                    continue;
                }
            }

            // Inline math: \( ... \)
            if (prose[i] == '\\' && i + 1 < len && prose[i + 1] == '(')
            {
                var closeIdx = FindClosingToken(prose, i + 2, @"\)");
                if (closeIdx >= 0)
                {
                    var expr = prose.Substring(i + 2, closeIdx - (i + 2));
                    sb.Append(EscapeMarkdownEmphasis(RenderLatexExpression(expr)));
                    i = closeIdx + 2;
                    continue;
                }
            }

            // Inline math: $ ... $ (single line, currency-safe)
            if (prose[i] == '$' && (i + 1 < len && prose[i + 1] != '$' && !char.IsWhiteSpace(prose[i + 1])))
            {
                var closeIdx = FindClosingInlineDollar(prose, i + 1);
                if (closeIdx > i + 1)
                {
                    var expr = prose.Substring(i + 1, closeIdx - (i + 1));
                    if (LooksLikeInlineMath(expr))
                    {
                        sb.Append(EscapeMarkdownEmphasis(RenderLatexExpression(expr)));
                        i = closeIdx + 1;
                        continue;
                    }
                }
            }

            sb.Append(prose[i]);
            i++;
        }

        return sb.ToString();
    }

    private static void AppendDisplayMath(StringBuilder sb, string expr)
    {
        var rendered = RenderLatexExpression(expr);
        if (string.IsNullOrWhiteSpace(rendered))
        {
            return;
        }

        var lines = rendered.Split('\n');
        if (sb.Length > 0 && sb[^1] != '\n')
        {
            sb.Append('\n');
        }

        if (sb.Length >= 2 && sb[^2] != '\n')
        {
            sb.Append('\n');
        }

        foreach (var line in lines)
        {
            sb.Append("> **");
            sb.Append(EscapeMarkdownEmphasis(line));
            sb.Append("**\n");
        }

        sb.Append('\n');
    }

    private static string EscapeMarkdownEmphasis(string text) =>
        text.Replace("_", @"\_", StringComparison.Ordinal)
            .Replace("*", @"\*", StringComparison.Ordinal);

    private static bool LooksLikeInlineMath(string expr)
    {
        if (string.IsNullOrWhiteSpace(expr) || expr.Contains('\n') || expr.Length > 200)
        {
            return false;
        }

        if (char.IsWhiteSpace(expr[0]) || char.IsWhiteSpace(expr[^1]))
        {
            return false;
        }

        // Reject plain prices like $100 or $19.99 (digits/commas/dots only).
        var hasMathCue = false;
        foreach (var ch in expr)
        {
            if (ch is '\\' or '^' or '_' or '=' or '+' or '-' or '*' or '/' or '<' or '>' or '≈' or '×' or '÷')
            {
                hasMathCue = true;
                break;
            }
        }

        if (hasMathCue)
        {
            return true;
        }

        // Single variable or short symbol like $N$, $H$, $f$
        return expr.Length <= 8 && expr.All(ch => char.IsLetterOrDigit(ch) || ch is '\'' or ' ');
    }

    private static int FindClosingInlineDollar(string text, int start)
    {
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                return -1;
            }

            if (text[i] == '\\')
            {
                i++;
                continue;
            }

            if (text[i] == '$')
            {
                if (i > start && char.IsWhiteSpace(text[i - 1]))
                {
                    return -1;
                }

                // Do not match if immediately followed by digit (e.g., $100 and $200).
                if (i + 1 < text.Length && char.IsDigit(text[i + 1]))
                {
                    return -1;
                }

                return i;
            }
        }

        return -1;
    }

    private static int FindClosingToken(string text, int start, string token)
    {
        var idx = start;
        while (idx <= text.Length - token.Length)
        {
            var found = text.IndexOf(token, idx, StringComparison.Ordinal);
            if (found < 0)
            {
                return -1;
            }

            if (found == 0 || text[found - 1] != '\\' || token.StartsWith('\\'))
            {
                return found;
            }

            idx = found + 1;
        }

        return -1;
    }

    private static int FindClosingBackticks(string text, int start, int count)
    {
        var i = start;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var run = 0;
                while (i + run < text.Length && text[i + run] == '`')
                {
                    run++;
                }

                if (run == count)
                {
                    return i;
                }

                i += run;
                continue;
            }

            i++;
        }

        return -1;
    }

    private static bool NeedsParensInFraction(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var depth = 0;
        foreach (var ch in value)
        {
            if (ch == '(') depth++;
            else if (ch == ')') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && ch is '+' or '-' or '=')
            {
                return true;
            }
        }

        return false;
    }

    private static string ReplaceBinaryCommand(
        string input,
        string[] commandNames,
        Func<string, string, string> formatter)
    {
        var sb = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if (input[i] == '\\' && TryMatchCommandName(input, i + 1, commandNames, out var nameLen))
            {
                var cursor = SkipSpaces(input, i + 1 + nameLen);
                if (TryReadBraceGroup(input, cursor, out var arg1, out var next1))
                {
                    var cursor2 = SkipSpaces(input, next1);
                    if (TryReadBraceGroup(input, cursor2, out var arg2, out var next2))
                    {
                        sb.Append(formatter(arg1, arg2));
                        i = next2;
                        continue;
                    }
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string ReplaceUnaryCommand(
        string input,
        string[] commandNames,
        Func<string, string> formatter)
    {
        var sb = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if (input[i] == '\\' && TryMatchCommandName(input, i + 1, commandNames, out var nameLen))
            {
                var cursor = SkipSpaces(input, i + 1 + nameLen);
                if (TryReadBraceGroup(input, cursor, out var arg, out var next))
                {
                    sb.Append(formatter(arg));
                    i = next;
                    continue;
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string ReplaceSqrt(string input)
    {
        var sb = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if (input[i] == '\\' && TryMatchCommandName(input, i + 1, ["sqrt"], out var nameLen))
            {
                var cursor = SkipSpaces(input, i + 1 + nameLen);
                var rootIndex = string.Empty;
                if (cursor < input.Length && input[cursor] == '[')
                {
                    var closeBracket = input.IndexOf(']', cursor + 1);
                    if (closeBracket > cursor)
                    {
                        rootIndex = input.Substring(cursor + 1, closeBracket - cursor - 1).Trim();
                        cursor = SkipSpaces(input, closeBracket + 1);
                    }
                }

                if (TryReadBraceGroup(input, cursor, out var arg, out var next))
                {
                    var rendered = RenderLatexExpression(arg);
                    var prefix = string.IsNullOrEmpty(rootIndex) ? "√" : $"{TryConvertScript(rootIndex, SuperscriptMap) ?? rootIndex}√";
                    sb.Append(rendered.Length <= 2 ? $"{prefix}{rendered}" : $"{prefix}({rendered})");
                    i = next;
                    continue;
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string ReplaceNamedSymbols(string input)
    {
        var sb = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if (input[i] == '\\' && i + 1 < input.Length && char.IsLetter(input[i + 1]))
            {
                var end = i + 1;
                while (end < input.Length && char.IsLetter(input[end]))
                {
                    end++;
                }

                var cmd = input.Substring(i + 1, end - (i + 1));
                if (SymbolMap.TryGetValue(cmd, out var replacement))
                {
                    sb.Append(replacement);
                    i = end;
                    continue;
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string ReplaceScripts(string input)
    {
        var sb = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if ((input[i] == '^' || input[i] == '_') && i + 1 < input.Length)
            {
                var isSup = input[i] == '^';
                string scriptText;
                int nextIdx;
                if (TryReadBraceGroup(input, i + 1, out var group, out var afterGroup))
                {
                    scriptText = group.Trim();
                    nextIdx = afterGroup;
                }
                else
                {
                    scriptText = input[i + 1].ToString();
                    nextIdx = i + 2;
                }

                var mapped = TryConvertScript(scriptText, isSup ? SuperscriptMap : SubscriptMap);
                if (mapped is not null)
                {
                    sb.Append(mapped);
                }
                else
                {
                    sb.Append(isSup ? '^' : '_');
                    sb.Append(scriptText);
                }

                i = nextIdx;
                continue;
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static string? TryConvertScript(string text, Dictionary<char, char> map)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!map.TryGetValue(ch, out var mapped))
            {
                return null;
            }

            sb.Append(mapped);
        }

        return sb.ToString();
    }

    private static bool TryMatchCommandName(string input, int start, string[] names, out int matchedLength)
    {
        matchedLength = 0;
        foreach (var name in names)
        {
            if (start + name.Length <= input.Length &&
                input.AsSpan(start, name.Length).SequenceEqual(name.AsSpan()))
            {
                var nextIdx = start + name.Length;
                if (nextIdx >= input.Length || !char.IsLetter(input[nextIdx]))
                {
                    matchedLength = name.Length;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryReadBraceGroup(string input, int start, out string content, out int nextIndex)
    {
        content = string.Empty;
        nextIndex = start;
        if (start >= input.Length || input[start] != '{')
        {
            return false;
        }

        var depth = 0;
        for (var i = start; i < input.Length; i++)
        {
            if (input[i] == '\\')
            {
                i++;
                continue;
            }

            if (input[i] == '{')
            {
                depth++;
            }
            else if (input[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    content = input.Substring(start + 1, i - start - 1);
                    nextIndex = i + 1;
                    return true;
                }
            }
        }

        return false;
    }

    private static int SkipSpaces(string input, int index)
    {
        while (index < input.Length && input[index] == ' ')
        {
            index++;
        }

        return index;
    }

    private static void AppendWithNewline(StringBuilder target, string chunk, ref bool hasOutput)
    {
        if (hasOutput)
        {
            target.Append('\n');
        }

        target.Append(chunk);
        hasOutput = true;
    }

    private static bool TryMatchOpeningFence(string line, out char fenceChar, out int fenceLen)
    {
        fenceChar = '\0';
        fenceLen = 0;
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent++;
        if (indent > 3 || indent >= line.Length) return false;
        var ch = line[indent];
        if (ch != '`' && ch != '~') return false;
        var len = 0;
        while (indent + len < line.Length && line[indent + len] == ch) len++;
        if (len < 3) return false;
        if (ch == '`' && line.AsSpan(indent + len).Contains('`')) return false;
        fenceChar = ch;
        fenceLen = len;
        return true;
    }

    private static bool IsClosingFence(string line, char fenceChar, int openingLen)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent++;
        if (indent > 3 || indent >= line.Length || line[indent] != fenceChar) return false;
        var len = 0;
        while (indent + len < line.Length && line[indent + len] == fenceChar) len++;
        return len >= openingLen && line.AsSpan(indent + len).Trim().IsEmpty;
    }
}
