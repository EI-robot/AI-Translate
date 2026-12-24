using AITranslate.Core.Models;

namespace AITranslate.Core.Config;

public sealed class AppConfig
{
    public string UiLanguage { get; set; } = LanguageCode.ChineseSimplified;
    public string ThemeMode { get; set; } = "System";
    public string PrimaryLanguage { get; set; } = LanguageCode.ChineseSimplified;
    public string SecondaryLanguage { get; set; } = LanguageCode.English;
    public string? PrimaryVlmProviderId { get; set; }
    public TtsMode TtsMode { get; set; } = TtsMode.SystemOffline;
    public string? TtsProviderId { get; set; }
    public List<ProviderConfig> Providers { get; set; } = [];
    public List<ScenePrompt> Scenes { get; set; } = [];
    public List<GlossaryEntry> Glossary { get; set; } = [];

    public static AppConfig CreateDefault() => new();
}
