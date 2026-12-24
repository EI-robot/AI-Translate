using System.Reflection;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;

namespace AITranslate.UI.Services;

public sealed class LocalizationService
{
    public const string ChineseSimplified = "zh-CN";
    public const string EnglishUnitedStates = "en-US";

    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly IReadOnlyDictionary<string, string> ResourceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [ChineseSimplified] = "AITranslate.UI.Localization.Strings.zh-CN.axaml",
        [EnglishUnitedStates] = "AITranslate.UI.Localization.Strings.en-US.axaml"
    };

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private ResourceDictionary? _activeAppDictionary;

    public LocalizationService(string initialLanguage = ChineseSimplified)
    {
        SetLanguage(initialLanguage);
    }

    public string CurrentLanguage { get; private set; } = ChineseSimplified;

    public event EventHandler<string>? LanguageChanged;

    public static IReadOnlyList<string> SupportedLanguages { get; } = [ChineseSimplified, EnglishUnitedStates];

    public static string NormalizeLanguageCode(string? langCode)
    {
        if (string.IsNullOrWhiteSpace(langCode))
        {
            return ChineseSimplified;
        }

        var normalized = langCode.Trim().Replace('_', '-').ToLowerInvariant();
        return normalized switch
        {
            "zh" or "zh-cn" or "zh-hans" => ChineseSimplified,
            "en" or "en-us" or "en-gb" => EnglishUnitedStates,
            _ => EnglishUnitedStates
        };
    }

    public void SetLanguage(string langCode)
    {
        var normalized = NormalizeLanguageCode(langCode);
        var entries = LoadEntries(normalized);

        CurrentLanguage = normalized;
        ApplyToAvaloniaApplication(entries);
        LanguageChanged?.Invoke(this, CurrentLanguage);
    }

    public string GetString(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        var current = LoadEntries(CurrentLanguage);
        if (current.TryGetValue(key, out var value))
        {
            return value;
        }

        var fallback = LoadEntries(EnglishUnitedStates);
        return fallback.TryGetValue(key, out var fallbackValue) ? fallbackValue : key;
    }

    public IReadOnlyDictionary<string, string> GetEntries(string langCode)
    {
        var normalized = NormalizeLanguageCode(langCode);
        return LoadEntries(normalized);
    }

    private IReadOnlyDictionary<string, string> LoadEntries(string normalizedLangCode)
    {
        if (_cache.TryGetValue(normalizedLangCode, out var cached))
        {
            return cached;
        }

        if (!ResourceNames.TryGetValue(normalizedLangCode, out var resourceName))
        {
            throw new ArgumentOutOfRangeException(nameof(normalizedLangCode), normalizedLangCode, "Unsupported localization language.");
        }

        var assembly = typeof(LocalizationService).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded localization resource not found: {resourceName}");

        var document = XDocument.Load(stream);
        var root = document.Root
            ?? throw new InvalidOperationException($"Invalid localization AXAML resource: {resourceName}");

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in root.Elements())
        {
            if (!string.Equals(element.Name.LocalName, "String", StringComparison.Ordinal))
            {
                continue;
            }

            var key = element.Attribute(XamlNamespace + "Key")?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            map[key] = element.Value;
        }

        _cache[normalizedLangCode] = map;
        return map;
    }

    private void ApplyToAvaloniaApplication(IReadOnlyDictionary<string, string> entries)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var dictionary = new ResourceDictionary();
        foreach (var (key, value) in entries)
        {
            dictionary[key] = value;
        }

        var merged = app.Resources.MergedDictionaries;
        if (_activeAppDictionary is not null)
        {
            merged.Remove(_activeAppDictionary);
        }

        merged.Add(dictionary);
        _activeAppDictionary = dictionary;
    }
}
