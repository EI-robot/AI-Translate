using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.LLM.Registry;
using Avalonia;
using Avalonia.Styling;

namespace AITranslate.UI.Services;

public sealed class AppStateService
{
    private readonly JsonConfigStore _configStore;
    private readonly LocalizationService _localizationService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public AppStateService(
        JsonConfigStore configStore,
        LocalizationService localizationService,
        IUiDispatcher? uiDispatcher = null,
        AppConfig? initialConfig = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _uiDispatcher = uiDispatcher ?? new InlineUiDispatcher();
        Config = initialConfig ?? CreateDefaultAppConfig();
    }

    public AppConfig Config { get; private set; }

    public bool NeedsOnboarding => !Config.Providers.Any(p => p.IsEnabled);

    public event EventHandler<AppConfig>? ConfigChanged;

    public static AppConfig CreateDefaultAppConfig() => new()
    {
        Providers = BuiltInProviderRegistry.CreateDefaultConfigs(),
        Scenes = CreateDefaultScenes()
    };

    public static List<ScenePrompt> CreateDefaultScenes() =>
    [
        new ScenePrompt
        {
            Id = "translate",
            Name = "翻译",
            Description = "Natural, accurate translation",
            IsBuiltIn = true,
            IsDefault = true,
            Messages =
            [
                new ChatMessageItem(
                    "system",
                    "You are a professional translator. Translate the user's text from $source to $target accurately and naturally. Output only the translation."),
                new ChatMessageItem("user", "$content")
            ]
        },
        new ScenePrompt
        {
            Id = "academic",
            Name = "学术",
            Description = "Academic & technical translation",
            IsBuiltIn = true,
            IsDefault = false,
            Messages =
            [
                new ChatMessageItem(
                    "system",
                    "You are an academic translator specializing in scientific and engineering literature. Translate the user's text from $source to $target with rigorous terminology and formal academic tone. Output only the translation."),
                new ChatMessageItem("user", "$content")
            ]
        },
        new ScenePrompt
        {
            Id = "polish",
            Name = "润色",
            Description = "Polish & refine expression",
            IsBuiltIn = true,
            IsDefault = false,
            Messages =
            [
                new ChatMessageItem(
                    "system",
                    "You are a professional editor. Polish and refine the user's text in $target for clarity, fluency, and natural phrasing while preserving its original meaning. Output only the polished text."),
                new ChatMessageItem("user", "$content")
            ]
        },
        new ScenePrompt
        {
            Id = "explain",
            Name = "解释",
            Description = "Explain meaning and nuance",
            IsBuiltIn = true,
            IsDefault = false,
            Messages =
            [
                new ChatMessageItem(
                    "system",
                    "You are a bilingual language tutor. Explain the meaning, key terms, grammar, and nuances of the user's text in $target concisely and clearly."),
                new ChatMessageItem("user", "$content")
            ]
        }
    ];

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var loaded = await _configStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (loaded.Providers.Count == 0)
        {
            loaded.Providers = BuiltInProviderRegistry.CreateDefaultConfigs();
        }

        if (loaded.Scenes.Count == 0)
        {
            loaded.Scenes = CreateDefaultScenes();
        }

        loaded.ThemeMode = JsonConfigStore.NormalizeThemeMode(loaded.ThemeMode);
        Config = loaded;

        _uiDispatcher.Post(() =>
        {
            ApplyPreferences();
            ConfigChanged?.Invoke(this, loaded);
        });
    }

    public async Task SaveConfigAsync(CancellationToken cancellationToken = default)
    {
        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = Config;
            snapshot.ThemeMode = JsonConfigStore.NormalizeThemeMode(snapshot.ThemeMode);
            await _configStore.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);

            _uiDispatcher.Post(() =>
            {
                ApplyPreferences();
                ConfigChanged?.Invoke(this, snapshot);
            });
        }
        finally
        {
            _saveLock.Release();
        }
    }

    public void ApplyPreferences()
    {
        _localizationService.SetLanguage(Config.UiLanguage);
        ApplyTheme(Config.ThemeMode);
    }

    public static void ApplyTheme(string? themeMode)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var normalized = JsonConfigStore.NormalizeThemeMode(themeMode);
        app.RequestedThemeVariant = normalized switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }
}
