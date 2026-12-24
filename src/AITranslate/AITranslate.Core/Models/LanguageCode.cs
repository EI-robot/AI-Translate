namespace AITranslate.Core.Models;

public static class LanguageCode
{
    public const string Auto = "auto";
    public const string ChineseSimplified = "zh-CN";
    public const string ChineseTraditional = "zh-TW";
    public const string English = "en";
    public const string Japanese = "ja";
    public const string Korean = "ko";
    public const string French = "fr";
    public const string German = "de";
    public const string Spanish = "es";
    public const string Russian = "ru";
    public const string Arabic = "ar";
    public const string Portuguese = "pt";
    public const string Italian = "it";

    public static bool IsAuto(string? code)
        => string.IsNullOrWhiteSpace(code)
           || string.Equals(code.Trim(), Auto, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? code)
    {
        if (IsAuto(code))
        {
            return Auto;
        }

        var trimmed = code!.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "zh_cn" or "zh-hans" => ChineseSimplified,
            "zh-tw" or "zh_tw" or "zh-hk" or "zh-hant" => ChineseTraditional,
            "en" or "en-us" or "en-gb" => English,
            "ja" or "jp" => Japanese,
            "ko" or "kr" => Korean,
            "fr" => French,
            "de" => German,
            "es" => Spanish,
            "ru" => Russian,
            "ar" => Arabic,
            "pt" => Portuguese,
            "it" => Italian,
            _ => trimmed
        };
    }
}
