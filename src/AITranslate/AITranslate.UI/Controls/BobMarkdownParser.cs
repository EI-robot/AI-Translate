using System.Text;

namespace AITranslate.UI.Controls;

public abstract record MarkdownInline(string Text);

public sealed record PlainRun(string Text) : MarkdownInline(Text);

public sealed record BoldRun(string Text) : MarkdownInline(Text);

public sealed record ItalicRun(string Text) : MarkdownInline(Text);

public sealed record InlineCodeRun(string Text) : MarkdownInline(Text);

public abstract record MarkdownBlock;

public sealed record ParagraphBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record HeadingBlock(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record CodeBlock(string Language, string Code, bool IsClosed = true) : MarkdownBlock;

public sealed record ListItemBlock(string Marker, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public static class BobMarkdownParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return [];
        }

        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');

        var blocks = new List<MarkdownBlock>();
        var paragraphLines = new List<string>();

        var inCodeFence = false;
        var codeLanguage = string.Empty;
        var codeLines = new List<string>();

        void FlushParagraph()
        {
            if (paragraphLines.Count == 0)
            {
                return;
            }

            var joined = string.Join('\n', paragraphLines);
            blocks.Add(new ParagraphBlock(ParseInlines(joined)));
            paragraphLines.Clear();
        }

        foreach (var rawLine in lines)
        {
            var trimmedStart = rawLine.TrimStart();

            if (inCodeFence)
            {
                if (IsFenceLine(trimmedStart))
                {
                    blocks.Add(new CodeBlock(codeLanguage, string.Join('\n', codeLines), IsClosed: true));
                    inCodeFence = false;
                    codeLanguage = string.Empty;
                    codeLines.Clear();
                }
                else
                {
                    codeLines.Add(rawLine);
                }

                continue;
            }

            if (IsFenceLine(trimmedStart))
            {
                FlushParagraph();
                inCodeFence = true;
                codeLanguage = ExtractFenceLanguage(trimmedStart);
                codeLines.Clear();
                continue;
            }

            if (string.IsNullOrWhiteSpace(rawLine))
            {
                FlushParagraph();
                continue;
            }

            if (TryParseHeading(trimmedStart, out var headingLevel, out var headingText))
            {
                FlushParagraph();
                blocks.Add(new HeadingBlock(headingLevel, ParseInlines(headingText)));
                continue;
            }

            if (TryParseListItem(trimmedStart, out var marker, out var itemText))
            {
                FlushParagraph();
                blocks.Add(new ListItemBlock(marker, ParseInlines(itemText)));
                continue;
            }

            paragraphLines.Add(rawLine);
        }

        if (inCodeFence)
        {
            // Streaming-safe: emit an unclosed code block while tokens are still arriving.
            blocks.Add(new CodeBlock(codeLanguage, string.Join('\n', codeLines), IsClosed: false));
        }
        else
        {
            FlushParagraph();
        }

        return blocks;
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var result = new List<MarkdownInline>();
        var plain = new StringBuilder();

        void FlushPlain()
        {
            if (plain.Length > 0)
            {
                result.Add(new PlainRun(plain.ToString()));
                plain.Clear();
            }
        }

        var i = 0;
        var len = text.Length;
        while (i < len)
        {
            var ch = text[i];

            if (ch == '`')
            {
                var closeIdx = text.IndexOf('`', i + 1);
                if (closeIdx > i + 1)
                {
                    FlushPlain();
                    result.Add(new InlineCodeRun(text[(i + 1)..closeIdx]));
                    i = closeIdx + 1;
                    continue;
                }
            }
            else if (ch == '*' && i + 1 < len && text[i + 1] == '*')
            {
                var closeIdx = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (closeIdx > i + 2)
                {
                    FlushPlain();
                    result.Add(new BoldRun(text[(i + 2)..closeIdx]));
                    i = closeIdx + 2;
                    continue;
                }
            }
            else if (ch == '*')
            {
                var closeIdx = FindClosingSingleAsterisk(text, i + 1);
                if (closeIdx > i + 1)
                {
                    FlushPlain();
                    result.Add(new ItalicRun(text[(i + 1)..closeIdx]));
                    i = closeIdx + 1;
                    continue;
                }
            }

            plain.Append(ch);
            i++;
        }

        FlushPlain();
        return result;
    }

    private static bool IsFenceLine(string trimmedStart) =>
        trimmedStart.StartsWith("```", StringComparison.Ordinal);

    private static string ExtractFenceLanguage(string trimmedStart)
    {
        var idx = 0;
        while (idx < trimmedStart.Length && trimmedStart[idx] == '`')
        {
            idx++;
        }

        return trimmedStart[idx..].Trim();
    }

    private static bool TryParseHeading(string trimmedStart, out int level, out string content)
    {
        level = 0;
        content = string.Empty;

        var hashes = 0;
        while (hashes < trimmedStart.Length && hashes < 3 && trimmedStart[hashes] == '#')
        {
            hashes++;
        }

        if (hashes == 0 || hashes >= trimmedStart.Length || trimmedStart[hashes] != ' ')
        {
            return false;
        }

        var text = trimmedStart[(hashes + 1)..].Trim();
        if (text.Length == 0)
        {
            return false;
        }

        level = hashes;
        content = text;
        return true;
    }

    private static bool TryParseListItem(string trimmedStart, out string marker, out string content)
    {
        marker = string.Empty;
        content = string.Empty;

        if (trimmedStart.Length >= 2 && (trimmedStart[0] == '-' || trimmedStart[0] == '*') && trimmedStart[1] == ' ')
        {
            marker = "•";
            content = trimmedStart[2..];
            return true;
        }

        var digits = 0;
        while (digits < trimmedStart.Length && char.IsAsciiDigit(trimmedStart[digits]))
        {
            digits++;
        }

        if (digits > 0 && digits + 1 < trimmedStart.Length && trimmedStart[digits] == '.' && trimmedStart[digits + 1] == ' ')
        {
            marker = $"{trimmedStart[..digits]}.";
            content = trimmedStart[(digits + 2)..];
            return true;
        }

        return false;
    }

    private static int FindClosingSingleAsterisk(string text, int startIndex)
    {
        for (var j = startIndex; j < text.Length; j++)
        {
            if (text[j] != '*')
            {
                continue;
            }

            // Skip '**' pairs when searching for a single-asterisk italic closer.
            if (j + 1 < text.Length && text[j + 1] == '*')
            {
                j++;
                continue;
            }

            return j;
        }

        return -1;
    }
}
