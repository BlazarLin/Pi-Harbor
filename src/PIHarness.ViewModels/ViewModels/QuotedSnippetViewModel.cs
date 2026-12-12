// Created: 2026-12-12
// Purpose: Represent a user-selected text snippet quoted into the composer as a dedicated visual
//          placeholder block (separate from PromptBox.Text) and expanded cleanly on send.

namespace PIHarness.App.ViewModels;

public sealed record QuotedSnippetViewModel(string Id, string FullText)
{
    public string PreviewText
    {
        get
        {
            var singleLine = FullText.ReplaceLineEndings(" ").Trim();
            while (singleLine.Contains("  ", StringComparison.Ordinal))
            {
                singleLine = singleLine.Replace("  ", " ", StringComparison.Ordinal);
            }

            return singleLine.Length > 140 ? singleLine[..140] + "…" : singleLine;
        }
    }

    public string ToMarkdownQuote() =>
        string.Join("\n", FullText.ReplaceLineEndings("\n").Trim().Split('\n').Select(line => "> " + line));
}
