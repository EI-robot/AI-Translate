using System.Text;
using System.Text.RegularExpressions;
using AITranslate.Core.Models;

namespace AITranslate.Core.Prompts;

public static partial class PromptRenderer
{
    public static IReadOnlyList<ChatMessageItem> Render(
        ScenePrompt scene,
        string sourceLang,
        string targetLang,
        string text,
        IReadOnlyList<GlossaryEntry>? glossary = null)
    {
        ArgumentNullException.ThrowIfNull(scene);

        var safeSource = sourceLang ?? string.Empty;
        var safeTarget = targetLang ?? string.Empty;
        var safeText = text ?? string.Empty;

        var rendered = new List<ChatMessageItem>(scene.Messages.Count + 1);
        foreach (var message in scene.Messages)
        {
            var content = SubstituteTokens(message.Content ?? string.Empty, safeSource, safeTarget, safeText);
            rendered.Add(new ChatMessageItem(message.Role, content));
        }

        var matchedGlossary = MatchGlossary(safeText, safeSource, safeTarget, glossary);
        if (matchedGlossary.Count > 0)
        {
            var glossaryBlock = FormatGlossaryBlock(matchedGlossary);
            var systemIndex = rendered.FindIndex(
                m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase));

            if (systemIndex >= 0)
            {
                var existing = rendered[systemIndex];
                var updatedContent = string.IsNullOrWhiteSpace(existing.Content)
                    ? glossaryBlock
                    : $"{existing.Content}\n\n{glossaryBlock}";
                rendered[systemIndex] = existing with { Content = updatedContent };
            }
            else
            {
                rendered.Insert(0, new ChatMessageItem("system", glossaryBlock));
            }
        }

        return rendered;
    }

    private static string SubstituteTokens(string template, string sourceLang, string targetLang, string text)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        return TokenRegex().Replace(template, match => match.Value switch
        {
            "$source" => sourceLang,
            "$target" => targetLang,
            "$content" => text,
            _ => match.Value
        });
    }

    private static List<GlossaryEntry> MatchGlossary(
        string text,
        string sourceLang,
        string targetLang,
        IReadOnlyList<GlossaryEntry>? glossary)
    {
        var matches = new List<GlossaryEntry>();
        if (glossary is null || glossary.Count == 0 || string.IsNullOrEmpty(text))
        {
            return matches;
        }

        foreach (var entry in glossary)
        {
            if (entry is null || !entry.IsEnabled)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.SourceTerm) || string.IsNullOrWhiteSpace(entry.TargetTerm))
            {
                continue;
            }

            if (!MatchesOptionalLanguage(entry.SourceLanguage, sourceLang) ||
                !MatchesOptionalLanguage(entry.TargetLanguage, targetLang))
            {
                continue;
            }

            if (text.Contains(entry.SourceTerm, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(entry);
            }
        }

        return matches;
    }

    private static bool MatchesOptionalLanguage(string? filterLang, string actualLang)
    {
        if (LanguageCode.IsAuto(filterLang))
        {
            return true;
        }

        return string.Equals(
            LanguageCode.Normalize(filterLang),
            LanguageCode.Normalize(actualLang),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatGlossaryBlock(List<GlossaryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Glossary (use these exact translations when applicable):");
        foreach (var entry in entries)
        {
            sb.Append("- ");
            sb.Append(entry.SourceTerm);
            sb.Append(" => ");
            sb.Append(entry.TargetTerm);
            if (!string.IsNullOrWhiteSpace(entry.Note))
            {
                sb.Append(" (");
                sb.Append(entry.Note.Trim());
                sb.Append(')');
            }

            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    [GeneratedRegex(@"\$(?:source|target|content)", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
