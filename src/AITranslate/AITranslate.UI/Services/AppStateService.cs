using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM.Registry;
using Avalonia;
using Avalonia.Styling;

namespace AITranslate.UI.Services;

public sealed class AppStateService
{
    private readonly JsonConfigStore _configStore;
    private readonly LocalizationService _localizationService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IPlatformSecureStorage? _secureStorage;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public AppStateService(
        JsonConfigStore configStore,
        LocalizationService localizationService,
        IUiDispatcher? uiDispatcher = null,
        AppConfig? initialConfig = null,
        IPlatformSecureStorage? secureStorage = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        _uiDispatcher = uiDispatcher ?? new InlineUiDispatcher();
        _secureStorage = secureStorage;
        Config = initialConfig ?? CreateDefaultAppConfig();
    }

    public static string GetApiKeyStorageKey(string providerId) => $"provider:{providerId}:apikey";

    public AppConfig Config { get; private set; }

    public LocalizationService Localization => _localizationService;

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
        loaded.AutoTranslateDebounceMs = JsonConfigStore.NormalizeAutoTranslateDebounceMs(loaded.AutoTranslateDebounceMs);
        loaded.Hotkeys = JsonConfigStore.NormalizeHotkeys(loaded.Hotkeys);

        if (_secureStorage is not null)
        {
            var migratedLegacyPlaintext = false;
            foreach (var provider in loaded.Providers)
            {
                if (string.IsNullOrWhiteSpace(provider.Id))
                {
                    continue;
                }

                var storageKey = GetApiKeyStorageKey(provider.Id);
                if (!string.IsNullOrWhiteSpace(provider.ApiKey))
                {
                    await _secureStorage.SetAsync(storageKey, provider.ApiKey, cancellationToken).ConfigureAwait(false);
                    migratedLegacyPlaintext = true;
                }
                else
                {
                    var storedSecret = await _secureStorage.GetAsync(storageKey, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(storedSecret))
                    {
                        provider.ApiKey = storedSecret;
                    }
                }
            }

            if (migratedLegacyPlaintext)
            {
                await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var scrubbed = CloneConfig(loaded, scrubApiKeys: true);
                    await _configStore.SaveAsync(scrubbed, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _saveLock.Release();
                }
            }
        }

        Config = loaded;

        _uiDispatcher.Post(() =>
        {
            ApplyPreferences();
            ConfigChanged?.Invoke(this, loaded);
        });
    }

    public async Task SaveConfigAsync(CancellationToken cancellationToken = default)
    {
        // Capture a deep-cloned snapshot synchronously before yielding so concurrent UI
        // mutations to Config.Providers / Scenes / Glossary cannot race with serialization.
        var snapshot = CloneConfig(Config, scrubApiKeys: false);
        snapshot.ThemeMode = JsonConfigStore.NormalizeThemeMode(snapshot.ThemeMode);
        snapshot.AutoTranslateDebounceMs = JsonConfigStore.NormalizeAutoTranslateDebounceMs(snapshot.AutoTranslateDebounceMs);
        snapshot.Hotkeys = JsonConfigStore.NormalizeHotkeys(snapshot.Hotkeys);
        Config.ThemeMode = snapshot.ThemeMode;
        Config.AutoTranslateDebounceMs = snapshot.AutoTranslateDebounceMs;
        Config.Hotkeys = JsonConfigStore.NormalizeHotkeys(snapshot.Hotkeys);

        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AppConfig configToPersist;
            if (_secureStorage is not null)
            {
                foreach (var provider in snapshot.Providers)
                {
                    if (string.IsNullOrWhiteSpace(provider.Id))
                    {
                        continue;
                    }

                    var storageKey = GetApiKeyStorageKey(provider.Id);
                    if (!string.IsNullOrWhiteSpace(provider.ApiKey))
                    {
                        await _secureStorage.SetAsync(storageKey, provider.ApiKey, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await _secureStorage.RemoveAsync(storageKey, cancellationToken).ConfigureAwait(false);
                    }
                }

                configToPersist = CloneConfig(snapshot, scrubApiKeys: true);
            }
            else
            {
                configToPersist = snapshot;
            }

            await _configStore.SaveAsync(configToPersist, cancellationToken).ConfigureAwait(false);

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

    private static AppConfig CloneConfig(AppConfig source, bool scrubApiKeys)
    {
        var providers = CopyListSnapshot(source.Providers)
            .Where(p => p is not null)
            .Select(p => new ProviderConfig
            {
                Id = p.Id,
                PresetId = p.PresetId,
                DisplayName = p.DisplayName,
                Protocol = p.Protocol,
                BaseUrl = p.BaseUrl,
                ApiKey = scrubApiKeys ? string.Empty : p.ApiKey,
                Model = p.Model,
                AvailableModels = CopyListSnapshot(p.AvailableModels),
                IsEnabled = p.IsEnabled,
                SortOrder = p.SortOrder,
                SupportsVision = p.SupportsVision,
                Temperature = p.Temperature,
                SendTemperature = p.SendTemperature,
                ExtraBodyJson = p.ExtraBodyJson
            })
            .ToList();

        var scenes = CopyListSnapshot(source.Scenes)
            .Where(s => s is not null)
            .Select(s => new ScenePrompt
            {
                Id = s.Id,
                Name = s.Name,
                Description = s.Description,
                IsBuiltIn = s.IsBuiltIn,
                IsDefault = s.IsDefault,
                Messages = CopyListSnapshot(s.Messages)
                    .Where(m => m is not null)
                    .Select(m => new ChatMessageItem(m.Role, m.Content))
                    .ToList()
            })
            .ToList();

        var glossary = CopyListSnapshot(source.Glossary)
            .Where(g => g is not null)
            .Select(g => new GlossaryEntry
            {
                SourceTerm = g.SourceTerm,
                TargetTerm = g.TargetTerm,
                SourceLanguage = g.SourceLanguage,
                TargetLanguage = g.TargetLanguage,
                Note = g.Note,
                IsEnabled = g.IsEnabled
            })
            .ToList();

        return new AppConfig
        {
            UiLanguage = source.UiLanguage,
            ThemeMode = source.ThemeMode,
            PrimaryLanguage = source.PrimaryLanguage,
            SecondaryLanguage = source.SecondaryLanguage,
            AutoTranslate = source.AutoTranslate,
            AutoTranslateDebounceMs = JsonConfigStore.NormalizeAutoTranslateDebounceMs(source.AutoTranslateDebounceMs),
            PrimaryVlmProviderId = source.PrimaryVlmProviderId,
            TtsMode = source.TtsMode,
            TtsProviderId = source.TtsProviderId,
            Hotkeys = JsonConfigStore.NormalizeHotkeys(source.Hotkeys),
            Providers = providers,
            Scenes = scenes,
            Glossary = glossary
        };
    }

    private static List<T> CopyListSnapshot<T>(List<T>? source)
    {
        if (source is null)
        {
            return [];
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                return [.. source];
            }
            catch (InvalidOperationException) when (attempt < 4)
            {
                Thread.Yield();
            }
            catch (ArgumentException) when (attempt < 4)
            {
                Thread.Yield();
            }
            catch (ArgumentOutOfRangeException) when (attempt < 4)
            {
                Thread.Yield();
            }
        }

        return [.. source];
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
