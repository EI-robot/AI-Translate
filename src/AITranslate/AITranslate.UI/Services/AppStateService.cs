using AITranslate.Core.Config;
using AITranslate.LLM.Registry;
using Avalonia;
using Avalonia.Styling;

namespace AITranslate.UI.Services;

public sealed class AppStateService
{
    private readonly JsonConfigStore _configStore;
    private readonly LocalizationService _localizationService;
    private readonly IUiDispatcher _uiDispatcher;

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
        Providers = BuiltInProviderRegistry.CreateDefaultConfigs()
    };

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var loaded = await _configStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (loaded.Providers.Count == 0)
        {
            loaded.Providers = BuiltInProviderRegistry.CreateDefaultConfigs();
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
        var snapshot = Config;
        snapshot.ThemeMode = JsonConfigStore.NormalizeThemeMode(snapshot.ThemeMode);
        await _configStore.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);

        _uiDispatcher.Post(() =>
        {
            ApplyPreferences();
            ConfigChanged?.Invoke(this, snapshot);
        });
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
