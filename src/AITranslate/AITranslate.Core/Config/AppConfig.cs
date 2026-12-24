using AITranslate.Core.Models;

namespace AITranslate.Core.Config;

public sealed class AppConfig
{
    public string UiLanguage { get; set; } = LanguageCode.ChineseSimplified;
    public string ThemeMode { get; set; } = "System";
    public string PrimaryLanguage { get; set; } = LanguageCode.ChineseSimplified;
    public string SecondaryLanguage { get; set; } = LanguageCode.English;
    public bool AutoTranslate { get; set; } = true;
    public int AutoTranslateDebounceMs { get; set; } = 500;
    public string? PrimaryVlmProviderId { get; set; }
    public TtsMode TtsMode { get; set; } = TtsMode.SystemOffline;
    public string? TtsProviderId { get; set; }
    public HotkeyConfig Hotkeys { get; set; } = HotkeyConfig.CreateDefault();
    public List<ProviderConfig> Providers { get; set; } = [];
    public List<ScenePrompt> Scenes { get; set; } = [];
    public List<GlossaryEntry> Glossary { get; set; } = [];

    public static AppConfig CreateDefault() => new();
}

public sealed class HotkeyConfig
{
    public const string DefaultShowHide = "Alt+Space";
    public const string DefaultSelectionTranslate = "Alt+D";
    public const string DefaultScreenshotTranslate = "Alt+S";

    public string ShowHide { get; set; } = DefaultShowHide;
    public string SelectionTranslate { get; set; } = DefaultSelectionTranslate;
    public string ScreenshotTranslate { get; set; } = DefaultScreenshotTranslate;

    public static HotkeyConfig CreateDefault() => new();
}
