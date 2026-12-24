using AITranslate.Core.Models;

namespace AITranslate.Core.Language;

public static class LanguageDetector
{
    private const int CjkCharacterWeight = 3;

    public static string Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return LanguageCode.Auto;
        }

        var cjkCount = 0;
        var kanaCount = 0;
        var hangulCount = 0;
        var cyrillicCount = 0;
        var arabicCount = 0;
        var latinCount = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            var cp = rune.Value;

            if (IsKana(cp))
            {
                kanaCount++;
            }
            else if (IsHangul(cp))
            {
                hangulCount++;
            }
            else if (IsCjkIdeograph(cp))
            {
                cjkCount++;
            }
            else if (IsCyrillic(cp))
            {
                cyrillicCount++;
            }
            else if (IsArabic(cp))
            {
                arabicCount++;
            }
            else if (IsLatinLetter(cp))
            {
                latinCount++;
            }
        }

        var totalScripts = cjkCount + kanaCount + hangulCount + cyrillicCount + arabicCount + latinCount;
        if (totalScripts == 0)
        {
            return LanguageCode.Auto;
        }

        // Each CJK / Kana / Hangul character typically conveys a syllable or word,
        // so weight them against alphabetic letters for mixed technical text.
        var japaneseScore = kanaCount > 0 ? (kanaCount + cjkCount) * CjkCharacterWeight : 0;
        var chineseScore = kanaCount == 0 ? cjkCount * CjkCharacterWeight : 0;
        var koreanScore = hangulCount * CjkCharacterWeight;
        var cyrillicScore = cyrillicCount;
        var arabicScore = arabicCount;
        var latinScore = latinCount;

        var bestLang = LanguageCode.English;
        var bestScore = latinScore;

        if (chineseScore > bestScore)
        {
            bestScore = chineseScore;
            bestLang = LanguageCode.ChineseSimplified;
        }

        if (japaneseScore > bestScore)
        {
            bestScore = japaneseScore;
            bestLang = LanguageCode.Japanese;
        }

        if (koreanScore > bestScore)
        {
            bestScore = koreanScore;
            bestLang = LanguageCode.Korean;
        }

        if (cyrillicScore > bestScore)
        {
            bestScore = cyrillicScore;
            bestLang = LanguageCode.Russian;
        }

        if (arabicScore > bestScore)
        {
            bestLang = LanguageCode.Arabic;
        }

        return bestLang;
    }

    public static (string DetectedSource, string EffectiveTarget) ResolveTargetLanguage(
        string? text,
        string? selectedSource,
        string? selectedTarget,
        string? primaryLang,
        string? secondaryLang)
    {
        var normalizedPrimary = LanguageCode.IsAuto(primaryLang)
            ? LanguageCode.ChineseSimplified
            : LanguageCode.Normalize(primaryLang);

        var normalizedSecondary = LanguageCode.IsAuto(secondaryLang)
            ? LanguageCode.English
            : LanguageCode.Normalize(secondaryLang);

        var detectedSource = LanguageCode.IsAuto(selectedSource)
            ? Detect(text)
            : LanguageCode.Normalize(selectedSource);

        if (!LanguageCode.IsAuto(selectedTarget))
        {
            return (detectedSource, LanguageCode.Normalize(selectedTarget));
        }

        if (LanguageCode.IsAuto(detectedSource))
        {
            return (LanguageCode.Auto, normalizedPrimary);
        }

        var effectiveTarget = IsSameLanguageFamily(detectedSource, normalizedPrimary)
            ? normalizedSecondary
            : normalizedPrimary;

        return (detectedSource, effectiveTarget);
    }

    private static bool IsSameLanguageFamily(string detected, string configured)
    {
        if (string.Equals(detected, configured, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Treat zh-CN / zh-TW as matching when auto-detecting Chinese scripts
        // so Chinese input flips to secondary language regardless of variant.
        return detected.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
               && configured.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsKana(int cp) =>
        (cp is >= 0x3040 and <= 0x309F) || // Hiragana
        (cp is >= 0x30A1 and <= 0x30FF and not 0x30FB and not 0x30FC) || // Katakana (exclude U+30A0, U+30FB, U+30FC punctuation)
        (cp is >= 0x31F0 and <= 0x31FF) || // Katakana Phonetic Extensions
        (cp is >= 0xFF66 and <= 0xFF9F);   // Halfwidth Katakana

    private static bool IsHangul(int cp) =>
        (cp is >= 0xAC00 and <= 0xD7AF) || // Hangul Syllables
        (cp is >= 0x1100 and <= 0x11FF) || // Hangul Jamo
        (cp is >= 0x3130 and <= 0x318F);   // Hangul Compatibility Jamo

    private static bool IsCjkIdeograph(int cp) =>
        (cp is >= 0x4E00 and <= 0x9FFF) ||   // CJK Unified Ideographs
        (cp is >= 0x3400 and <= 0x4DBF) ||   // CJK Extension A
        (cp is >= 0xF900 and <= 0xFAFF) ||   // CJK Compatibility Ideographs
        (cp is >= 0x20000 and <= 0x2CEAF);   // CJK Extensions B-E

    private static bool IsCyrillic(int cp) =>
        (cp is >= 0x0400 and <= 0x04FF) ||
        (cp is >= 0x0500 and <= 0x052F);

    private static bool IsArabic(int cp) =>
        (cp is >= 0x0600 and <= 0x06FF) ||
        (cp is >= 0x0750 and <= 0x077F) ||
        (cp is >= 0x08A0 and <= 0x08FF);

    private static bool IsLatinLetter(int cp) =>
        (cp is >= 'A' and <= 'Z') ||
        (cp is >= 'a' and <= 'z') ||
        (cp is >= 0x00C0 and <= 0x00FF && cp != 0x00D7 && cp != 0x00F7) ||
        (cp is >= 0x0100 and <= 0x024F);
}
