using System.Reflection;
using System.Runtime.Versioning;
using System.Xml.Linq;
using AITranslate.UI.Services;

namespace AITranslate.Tests.UI;

public class LocalizationAndTokensTests
{
    private static readonly string[] ForbiddenWindowsAssemblies =
    [
        "WindowsBase",
        "PresentationCore",
        "PresentationFramework",
        "System.Windows",
        "System.Windows.Forms"
    ];

    private static readonly string[] RequiredBrushTokens =
    [
        "BobWindowBg",
        "BobCardBg",
        "BobSubtleBg",
        "BobHoverBg",
        "BobBorderBrush",
        "BobTextPrimary",
        "BobTextSecondary",
        "BobAccentBrush",
        "BobSuccessBrush",
        "BobDangerBrush",
        "BobPillActiveBg",
        "BobPillActiveFg"
    ];

    private static readonly string[] RequiredRadiusAndSpacingTokens =
    [
        "BobRadiusWindow",
        "BobRadiusCard",
        "BobRadiusControl",
        "BobRadiusBadge",
        "BobSpacingXs",
        "BobSpacingSm",
        "BobSpacingMd",
        "BobSpacingLg",
        "BobSpacingXl",
        "BobPaddingCard",
        "BobPaddingWindow",
        "BobFontSizeCaption",
        "BobFontSizeBody",
        "BobFontSizeSubtitle",
        "BobFontSizeTitle",
        "BobFontSizeHeading"
    ];

    [Fact]
    public void LocalizationDictionaries_HaveIdenticalNonEmptyKeysAndTributeStrings()
    {
        var localization = new LocalizationService();
        var zhEntries = localization.GetEntries(LocalizationService.ChineseSimplified);
        var enEntries = localization.GetEntries(LocalizationService.EnglishUnitedStates);

        Assert.NotEmpty(zhEntries);
        Assert.Equal(zhEntries.Count, enEntries.Count);

        var zhKeys = zhEntries.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var enKeys = enEntries.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(zhKeys, enKeys);

        foreach (var (key, value) in zhEntries)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"zh-CN string for key '{key}' is empty.");
        }

        foreach (var (key, value) in enEntries)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"en-US string for key '{key}' is empty.");
        }

        Assert.Contains("zggsong", zhEntries["About.TributeBody"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("STranslate", zhEntries["About.TributeBody"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("zggsong", enEntries["About.TributeBody"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("STranslate", enEntries["About.TributeBody"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LocalizationService_SwitchesBetweenEnglishAndChineseCleanly()
    {
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var changedLanguages = new List<string>();
        localization.LanguageChanged += (_, lang) => changedLanguages.Add(lang);

        Assert.Equal("zh-CN", localization.CurrentLanguage);
        Assert.Equal("翻译", localization.GetString("Main.TranslateButton"));
        Assert.Equal("偏好设置", localization.GetString("Settings.Title"));

        localization.SetLanguage("en-US");
        Assert.Equal("en-US", localization.CurrentLanguage);
        Assert.Equal("Translate", localization.GetString("Main.TranslateButton"));
        Assert.Equal("Preferences", localization.GetString("Settings.Title"));

        localization.SetLanguage("zh-CN");
        Assert.Equal("zh-CN", localization.CurrentLanguage);
        Assert.Equal("翻译", localization.GetString("Main.TranslateButton"));
        Assert.Equal(["en-US", "zh-CN"], changedLanguages);

        // Unknown key falls back to the key itself rather than throwing.
        Assert.Equal("Missing.Key", localization.GetString("Missing.Key"));
    }

    [Fact]
    public void BobDesignTokens_DefinesLightAndDarkPalettesAndLayoutTokens()
    {
        var uiAssembly = typeof(LocalizationService).Assembly;
        using var stream = uiAssembly.GetManifestResourceStream("AITranslate.UI.Themes.BobDesignTokens.axaml");
        Assert.NotNull(stream);

        var xamlNs = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var doc = XDocument.Load(stream!);
        var root = doc.Root;
        Assert.NotNull(root);

        var themeDictionaries = root!
            .Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(xamlNs + "Key") is not null)
            .ToDictionary(e => e.Attribute(xamlNs + "Key")!.Value, e => e, StringComparer.Ordinal);

        Assert.True(themeDictionaries.ContainsKey("Light"), "BobDesignTokens.axaml must define Light ThemeDictionary.");
        Assert.True(themeDictionaries.ContainsKey("Dark"), "BobDesignTokens.axaml must define Dark ThemeDictionary.");

        foreach (var theme in new[] { "Light", "Dark" })
        {
            var brushKeys = themeDictionaries[theme]
                .Elements()
                .Select(e => e.Attribute(xamlNs + "Key")?.Value)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var token in RequiredBrushTokens)
            {
                Assert.Contains(token, brushKeys);
            }
        }

        var rootKeys = root
            .Elements()
            .Select(e => e.Attribute(xamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var token in RequiredRadiusAndSpacingTokens)
        {
            Assert.Contains(token, rootKeys);
        }
    }

    [Fact]
    public void InlineUiDispatcher_ExecutesActionSynchronously()
    {
        IUiDispatcher dispatcher = new InlineUiDispatcher();
        var executed = false;

        dispatcher.Post(() => executed = true);

        Assert.True(executed);
    }

    [Fact]
    public void UiAssembly_HasZeroWindowsOrWpfDependencies()
    {
        var assembly = typeof(LocalizationService).Assembly;
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        foreach (var forbidden in ForbiddenWindowsAssemblies)
        {
            Assert.DoesNotContain(
                referencedNames,
                name => string.Equals(name, forbidden, StringComparison.OrdinalIgnoreCase));
        }

        var targetFramework = assembly.GetCustomAttribute<TargetFrameworkAttribute>();
        Assert.NotNull(targetFramework);
        Assert.StartsWith(".NETCoreApp,Version=v10.0", targetFramework!.FrameworkName, StringComparison.Ordinal);
    }
}
