using System.Collections.ObjectModel;
using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed record ThemeModeOption(string Value, string Label);

public sealed record TtsModeOption(TtsMode Mode, string Label);

public sealed record ProviderChoiceOption(string Id, string DisplayName);

public sealed partial class GeneralSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppStateService _appState;
    private readonly LocalizationService _localization;
    private readonly IUiDispatcher _uiDispatcher;
    private bool _isInitializing;
    private bool _disposed;

    public GeneralSettingsViewModel(
        AppStateService appState,
        LocalizationService localization,
        IUiDispatcher uiDispatcher)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        UiLanguageOptions =
        [
            new LanguageOption(LocalizationService.ChineseSimplified, "简体中文 (zh-CN)"),
            new LanguageOption(LocalizationService.EnglishUnitedStates, "English (en-US)")
        ];

        ThemeModeOptions = new ObservableCollection<ThemeModeOption>();

        AutoFlipLanguageOptions =
        [
            new LanguageOption(LanguageCode.ChineseSimplified, "中文(简)"),
            new LanguageOption(LanguageCode.ChineseTraditional, "中文(繁)"),
            new LanguageOption(LanguageCode.English, "English"),
            new LanguageOption(LanguageCode.Japanese, "日本語"),
            new LanguageOption(LanguageCode.Korean, "한국어"),
            new LanguageOption(LanguageCode.French, "Français"),
            new LanguageOption(LanguageCode.German, "Deutsch"),
            new LanguageOption(LanguageCode.Spanish, "Español"),
            new LanguageOption(LanguageCode.Russian, "Русский"),
            new LanguageOption(LanguageCode.Portuguese, "Português"),
            new LanguageOption(LanguageCode.Italian, "Italiano"),
            new LanguageOption(LanguageCode.Arabic, "العربية")
        ];

        TtsModeOptions = new ObservableCollection<TtsModeOption>();

        TtsProviderOptions = new ObservableCollection<ProviderChoiceOption>();

        _isInitializing = true;
        try
        {
            PopulateLocalizedOptions();

            var config = _appState.Config;
            _uiLanguage = LocalizationService.NormalizeLanguageCode(config.UiLanguage);
            _selectedUiLanguageOption = FindUiLanguageOption(_uiLanguage);

            _themeMode = JsonConfigStore.NormalizeThemeMode(config.ThemeMode);
            _selectedThemeModeOption = FindThemeModeOption(_themeMode);

            _autoTranslate = config.AutoTranslate;

            _primaryLanguage = NormalizeNonAutoLanguage(config.PrimaryLanguage, LanguageCode.ChineseSimplified);
            _selectedPrimaryLanguageOption = FindAutoFlipOption(_primaryLanguage);

            _secondaryLanguage = NormalizeNonAutoLanguage(config.SecondaryLanguage, LanguageCode.English);
            _selectedSecondaryLanguageOption = FindAutoFlipOption(_secondaryLanguage);

            _ttsMode = config.TtsMode;
            _selectedTtsModeOption = FindTtsModeOption(_ttsMode);

            SyncTtsProviders(config);
            _ttsProviderId = config.TtsProviderId;
            _selectedTtsProviderOption = FindTtsProviderOption(_ttsProviderId);
        }
        finally
        {
            _isInitializing = false;
        }

        _appState.ConfigChanged += OnAppConfigChanged;
        _localization.LanguageChanged += OnLanguageChanged;
    }

    public IReadOnlyList<LanguageOption> UiLanguageOptions { get; }

    public ObservableCollection<ThemeModeOption> ThemeModeOptions { get; }

    public IReadOnlyList<LanguageOption> AutoFlipLanguageOptions { get; }

    public ObservableCollection<TtsModeOption> TtsModeOptions { get; }

    public ObservableCollection<ProviderChoiceOption> TtsProviderOptions { get; }

    [ObservableProperty]
    private string _uiLanguage;

    [ObservableProperty]
    private LanguageOption _selectedUiLanguageOption;

    [ObservableProperty]
    private string _themeMode;

    [ObservableProperty]
    private ThemeModeOption _selectedThemeModeOption;

    [ObservableProperty]
    private bool _autoTranslate;

    [ObservableProperty]
    private string _primaryLanguage;

    [ObservableProperty]
    private LanguageOption _selectedPrimaryLanguageOption;

    [ObservableProperty]
    private string _secondaryLanguage;

    [ObservableProperty]
    private LanguageOption _selectedSecondaryLanguageOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLlmTtsMode))]
    private TtsMode _ttsMode;

    [ObservableProperty]
    private TtsModeOption _selectedTtsModeOption;

    [ObservableProperty]
    private string? _ttsProviderId;

    [ObservableProperty]
    private ProviderChoiceOption? _selectedTtsProviderOption;

    public bool IsLlmTtsMode => TtsMode == TtsMode.LlmApi;

    partial void OnUiLanguageChanged(string value)
    {
        var normalized = LocalizationService.NormalizeLanguageCode(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            UiLanguage = normalized;
            return;
        }

        var option = FindUiLanguageOption(normalized);
        if (!Equals(SelectedUiLanguageOption, option))
        {
            SelectedUiLanguageOption = option;
        }

        if (_isInitializing)
        {
            return;
        }

        _appState.Config.UiLanguage = normalized;
        _localization.SetLanguage(normalized);
    }

    partial void OnSelectedUiLanguageOptionChanged(LanguageOption value)
    {
        if (value is not null && !string.Equals(UiLanguage, value.Code, StringComparison.OrdinalIgnoreCase))
        {
            UiLanguage = value.Code;
        }
    }

    partial void OnThemeModeChanged(string value)
    {
        var normalized = JsonConfigStore.NormalizeThemeMode(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            ThemeMode = normalized;
            return;
        }

        var option = FindThemeModeOption(normalized);
        if (!Equals(SelectedThemeModeOption, option))
        {
            SelectedThemeModeOption = option;
        }

        if (_isInitializing)
        {
            return;
        }

        _appState.Config.ThemeMode = normalized;
        AppStateService.ApplyTheme(normalized);
    }

    partial void OnSelectedThemeModeOptionChanged(ThemeModeOption value)
    {
        if (value is not null && !string.Equals(ThemeMode, value.Value, StringComparison.OrdinalIgnoreCase))
        {
            ThemeMode = value.Value;
        }
    }

    partial void OnAutoTranslateChanged(bool value)
    {
        if (_isInitializing)
        {
            return;
        }

        _appState.Config.AutoTranslate = value;
    }

    partial void OnPrimaryLanguageChanged(string value)
    {
        var normalized = NormalizeNonAutoLanguage(value, LanguageCode.ChineseSimplified);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            PrimaryLanguage = normalized;
            return;
        }

        var option = FindAutoFlipOption(normalized);
        if (!Equals(SelectedPrimaryLanguageOption, option))
        {
            SelectedPrimaryLanguageOption = option;
        }

        if (_isInitializing)
        {
            return;
        }

        _appState.Config.PrimaryLanguage = normalized;
    }

    partial void OnSelectedPrimaryLanguageOptionChanged(LanguageOption value)
    {
        if (value is not null && !string.Equals(PrimaryLanguage, value.Code, StringComparison.OrdinalIgnoreCase))
        {
            PrimaryLanguage = value.Code;
        }
    }

    partial void OnSecondaryLanguageChanged(string value)
    {
        var normalized = NormalizeNonAutoLanguage(value, LanguageCode.English);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            SecondaryLanguage = normalized;
            return;
        }

        var option = FindAutoFlipOption(normalized);
        if (!Equals(SelectedSecondaryLanguageOption, option))
        {
            SelectedSecondaryLanguageOption = option;
        }

        if (_isInitializing)
        {
            return;
        }

        _appState.Config.SecondaryLanguage = normalized;
    }

    partial void OnSelectedSecondaryLanguageOptionChanged(LanguageOption value)
    {
        if (value is not null && !string.Equals(SecondaryLanguage, value.Code, StringComparison.OrdinalIgnoreCase))
        {
            SecondaryLanguage = value.Code;
        }
    }

    partial void OnTtsModeChanged(TtsMode value)
    {
        var option = FindTtsModeOption(value);
        if (!Equals(SelectedTtsModeOption, option))
        {
            SelectedTtsModeOption = option;
        }

        if (_isInitializing)
        {
            return;
        }

        _appState.Config.TtsMode = value;
    }

    partial void OnSelectedTtsModeOptionChanged(TtsModeOption value)
    {
        if (value is not null && TtsMode != value.Mode)
        {
            TtsMode = value.Mode;
        }
    }

    partial void OnTtsProviderIdChanged(string? value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        var option = FindTtsProviderOption(normalized);
        if (!Equals(SelectedTtsProviderOption, option))
        {
            SelectedTtsProviderOption = option;
        }

        if (_isInitializing)
        {
            return;
        }

        _appState.Config.TtsProviderId = normalized;
    }

    partial void OnSelectedTtsProviderOptionChanged(ProviderChoiceOption? value)
    {
        var id = value?.Id;
        if (!string.Equals(TtsProviderId, id, StringComparison.OrdinalIgnoreCase))
        {
            TtsProviderId = id;
        }
    }

    [RelayCommand]
    private async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        var config = _appState.Config;
        config.UiLanguage = LocalizationService.NormalizeLanguageCode(UiLanguage);
        config.ThemeMode = JsonConfigStore.NormalizeThemeMode(ThemeMode);
        config.AutoTranslate = AutoTranslate;
        config.PrimaryLanguage = NormalizeNonAutoLanguage(PrimaryLanguage, LanguageCode.ChineseSimplified);
        config.SecondaryLanguage = NormalizeNonAutoLanguage(SecondaryLanguage, LanguageCode.English);
        config.TtsMode = TtsMode;
        config.TtsProviderId = string.IsNullOrWhiteSpace(TtsProviderId) ? null : TtsProviderId.Trim();

        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnLanguageChanged(object? sender, string language)
    {
        _uiDispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            var wasInitializing = _isInitializing;
            _isInitializing = true;
            try
            {
                PopulateLocalizedOptions();
                SelectedThemeModeOption = FindThemeModeOption(ThemeMode);
                SelectedTtsModeOption = FindTtsModeOption(TtsMode);
            }
            finally
            {
                _isInitializing = wasInitializing;
            }
        });
    }

    private void PopulateLocalizedOptions()
    {
        ThemeModeOptions.Clear();
        ThemeModeOptions.Add(new ThemeModeOption("System", _localization.GetString("General.Theme.System")));
        ThemeModeOptions.Add(new ThemeModeOption("Light", _localization.GetString("General.Theme.Light")));
        ThemeModeOptions.Add(new ThemeModeOption("Dark", _localization.GetString("General.Theme.Dark")));

        TtsModeOptions.Clear();
        TtsModeOptions.Add(new TtsModeOption(TtsMode.SystemOffline, _localization.GetString("General.TtsMode.SystemOffline")));
        TtsModeOptions.Add(new TtsModeOption(TtsMode.LlmApi, _localization.GetString("General.TtsMode.LlmApi")));
    }

    private void OnAppConfigChanged(object? sender, AppConfig config)
    {
        _uiDispatcher.Post(() =>
        {
            SyncTtsProviders(config);
            SelectedTtsProviderOption = FindTtsProviderOption(TtsProviderId);
        });
    }

    private void SyncTtsProviders(AppConfig config)
    {
        TtsProviderOptions.Clear();
        foreach (var provider in config.Providers.OrderBy(p => p.SortOrder))
        {
            TtsProviderOptions.Add(new ProviderChoiceOption(provider.Id, provider.DisplayName));
        }
    }

    private LanguageOption FindUiLanguageOption(string code) =>
        UiLanguageOptions.FirstOrDefault(o => string.Equals(o.Code, code, StringComparison.OrdinalIgnoreCase))
        ?? UiLanguageOptions[0];

    private ThemeModeOption FindThemeModeOption(string mode) =>
        ThemeModeOptions.FirstOrDefault(o => string.Equals(o.Value, mode, StringComparison.OrdinalIgnoreCase))
        ?? ThemeModeOptions[0];

    private LanguageOption FindAutoFlipOption(string code) =>
        AutoFlipLanguageOptions.FirstOrDefault(o => string.Equals(o.Code, code, StringComparison.OrdinalIgnoreCase))
        ?? AutoFlipLanguageOptions[0];

    private TtsModeOption FindTtsModeOption(TtsMode mode) =>
        TtsModeOptions.FirstOrDefault(o => o.Mode == mode)
        ?? TtsModeOptions[0];

    private ProviderChoiceOption? FindTtsProviderOption(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return TtsProviderOptions.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeNonAutoLanguage(string? code, string fallback)
    {
        var normalized = LanguageCode.Normalize(code);
        return LanguageCode.IsAuto(normalized) ? fallback : normalized;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _appState.ConfigChanged -= OnAppConfigChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
    }
}
