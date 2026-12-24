using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using AITranslate.Core.Config;
using AITranslate.Core.Language;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed record LanguageOption(string Code, string Label);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppStateService _appState;
    private readonly TranslationPipeline _translationPipeline;
    private readonly IPlatformClipboardService _clipboardService;
    private readonly IPlatformTtsService _ttsService;
    private readonly ITtsOrchestrator _ttsOrchestrator;
    private readonly IUiDispatcher _uiDispatcher;

    private readonly bool _isInitialized;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cardRetryCts = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _batchCts;
    private CancellationTokenSource? _debounceCts;
    private bool _suppressAutoTranslate;
    private IReadOnlyList<string> _failedHotkeyGestures = [];
    private int _translationVersion;

    public MainWindowViewModel(
        AppStateService appState,
        TranslationPipeline translationPipeline,
        IPlatformClipboardService clipboardService,
        IPlatformTtsService ttsService,
        IUiDispatcher uiDispatcher,
        ITtsOrchestrator? ttsOrchestrator = null)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _translationPipeline = translationPipeline ?? throw new ArgumentNullException(nameof(translationPipeline));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _ttsService = ttsService ?? throw new ArgumentNullException(nameof(ttsService));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _ttsOrchestrator = ttsOrchestrator ?? new TtsOrchestrator(
            _ttsService,
            llmTtsAdapter: null,
            audioPlayer: null,
            appState: _appState);

        LanguageOptions =
        [
            new LanguageOption(LanguageCode.Auto, "Auto"),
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

        Cards = new ObservableCollection<TranslationCardViewModel>();
        Scenes = new ObservableCollection<ScenePrompt>();

        _sourceLanguageOption = LanguageOptions[0];
        _targetLanguageOption = LanguageOptions[0];

        SyncScenesFromConfig(_appState.Config);
        _selectedSceneId = ResolveInitialSceneId(_appState.Config);
        _selectedScene = Scenes.FirstOrDefault(s => string.Equals(s.Id, _selectedSceneId, StringComparison.OrdinalIgnoreCase))
            ?? Scenes.FirstOrDefault();

        HasEnabledProviders = !_appState.NeedsOnboarding;
        _appState.ConfigChanged += OnAppConfigChanged;

        _isInitialized = true;
    }

    public IReadOnlyList<LanguageOption> LanguageOptions { get; }

    public ObservableCollection<TranslationCardViewModel> Cards { get; }

    public ObservableCollection<ScenePrompt> Scenes { get; }

    /// <summary>
    /// Tracks the most recent translation task triggered by TranslateCommand or scene switching.
    /// </summary>
    public Task? ActiveTranslationTask { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CharacterCount))]
    [NotifyPropertyChangedFor(nameof(HasSourceText))]
    private string _sourceText = string.Empty;

    [ObservableProperty]
    private string _detectedLanguageLabel = "AUTO";

    [ObservableProperty]
    private string _sourceLanguage = LanguageCode.Auto;

    [ObservableProperty]
    private string _targetLanguage = LanguageCode.Auto;

    [ObservableProperty]
    private string _effectiveTargetLanguage = LanguageCode.ChineseSimplified;

    [ObservableProperty]
    private LanguageOption _sourceLanguageOption;

    [ObservableProperty]
    private LanguageOption _targetLanguageOption;

    [ObservableProperty]
    private string _selectedSceneId = "translate";

    [ObservableProperty]
    private ScenePrompt? _selectedScene;

    [ObservableProperty]
    private bool _isTopmost;

    [ObservableProperty]
    private bool _isTranslating;

    [ObservableProperty]
    private bool _hasEnabledProviders;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScreenshotNotice))]
    private string? _screenshotNotice;

    public bool HasScreenshotNotice => !string.IsNullOrWhiteSpace(ScreenshotNotice);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHotkeyConflictNotice))]
    private string? _hotkeyConflictNotice;

    public bool HasHotkeyConflictNotice => !string.IsNullOrWhiteSpace(HotkeyConflictNotice);

    public int CharacterCount => SourceText?.Length ?? 0;

    public bool HasSourceText => !string.IsNullOrWhiteSpace(SourceText);

    public event EventHandler? OpenSettingsRequested;

    public event EventHandler? OpenHotkeysSettingsRequested;

    public event EventHandler? OpenHistoryRequested;

    public event EventHandler? ScreenshotTranslateRequested;

    partial void OnSourceTextChanged(string value)
    {
        UpdateLanguageDetectionPreview(value);
        ScheduleDebouncedAutoTranslate(value);
    }

    partial void OnSourceLanguageChanged(string value)
    {
        var normalized = LanguageCode.Normalize(value);
        if (!string.Equals(SourceLanguageOption.Code, normalized, StringComparison.OrdinalIgnoreCase))
        {
            var match = FindLanguageOption(normalized);
            if (match is not null)
            {
                SourceLanguageOption = match;
            }
        }

        UpdateLanguageDetectionPreview(SourceText);
    }

    partial void OnTargetLanguageChanged(string value)
    {
        var normalized = LanguageCode.Normalize(value);
        if (!string.Equals(TargetLanguageOption.Code, normalized, StringComparison.OrdinalIgnoreCase))
        {
            var match = FindLanguageOption(normalized);
            if (match is not null)
            {
                TargetLanguageOption = match;
            }
        }

        UpdateLanguageDetectionPreview(SourceText);
    }

    partial void OnSourceLanguageOptionChanged(LanguageOption value)
    {
        if (value is not null && !string.Equals(SourceLanguage, value.Code, StringComparison.OrdinalIgnoreCase))
        {
            SourceLanguage = value.Code;
        }
    }

    partial void OnTargetLanguageOptionChanged(LanguageOption value)
    {
        if (value is not null && !string.Equals(TargetLanguage, value.Code, StringComparison.OrdinalIgnoreCase))
        {
            TargetLanguage = value.Code;
        }
    }

    partial void OnSelectedSceneChanged(ScenePrompt? value)
    {
        if (value is not null && !string.Equals(SelectedSceneId, value.Id, StringComparison.OrdinalIgnoreCase))
        {
            SelectedSceneId = value.Id;
        }
    }

    partial void OnSelectedSceneIdChanged(string value)
    {
        if (SelectedScene is null || !string.Equals(SelectedScene.Id, value, StringComparison.OrdinalIgnoreCase))
        {
            var matched = Scenes.FirstOrDefault(s => string.Equals(s.Id, value, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                SelectedScene = matched;
            }
        }

        if (_isInitialized && !string.IsNullOrWhiteSpace(SourceText))
        {
            ActiveTranslationTask = TranslateCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TranslateAsync(CancellationToken cancellationToken = default)
    {
        CancelPendingDebounce();

        if (string.IsNullOrWhiteSpace(SourceText))
        {
            return;
        }

        CancelInFlightTranslations();

        var version = Interlocked.Increment(ref _translationVersion);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _batchCts = linkedCts;

        var textToTranslate = SourceText;
        var sourceLang = SourceLanguage;
        var targetLang = TargetLanguage;
        var sceneId = SelectedSceneId;

        var config = _appState.Config;
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            textToTranslate,
            sourceLang,
            targetLang,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        var enabledProviders = config.Providers
            .Where(p => p.IsEnabled)
            .OrderBy(p => p.SortOrder)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cardMap = new Dictionary<string, TranslationCardViewModel>(StringComparer.OrdinalIgnoreCase);

        _uiDispatcher.Post(() =>
        {
            if (Volatile.Read(ref _translationVersion) != version)
            {
                return;
            }

            DetectedLanguageLabel = FormatLanguageBadge(detectedSource);
            EffectiveTargetLanguage = effectiveTarget;
            HasEnabledProviders = enabledProviders.Count > 0;
            ScreenshotNotice = null;
            IsTranslating = enabledProviders.Count > 0;

            Cards.Clear();
            foreach (var provider in enabledProviders)
            {
                var card = new TranslationCardViewModel(
                    providerId: provider.Id,
                    presetId: provider.PresetId,
                    displayName: provider.DisplayName,
                    model: provider.Model,
                    sortOrder: provider.SortOrder,
                    clipboardService: _clipboardService,
                    ttsService: _ttsService,
                    retryHandler: c => RetryCardCommand.ExecuteAsync(c),
                    targetLanguage: effectiveTarget,
                    ttsOrchestrator: _ttsOrchestrator,
                    uiDispatcher: _uiDispatcher);

                cardMap[provider.Id] = card;
                Cards.Add(card);
            }
        });

        if (enabledProviders.Count == 0)
        {
            return;
        }

        var request = new TranslationRequest(
            SourceText: textToTranslate,
            SourceLanguage: sourceLang,
            TargetLanguage: targetLang,
            SceneId: sceneId,
            SaveToHistory: true);

        try
        {
            await _translationPipeline.TranslateAllAsync(
                request,
                onUpdate: update =>
                {
                    _uiDispatcher.Post(() =>
                    {
                        if (Volatile.Read(ref _translationVersion) != version)
                        {
                            return;
                        }

                        if (cardMap.TryGetValue(update.ProviderId, out var card))
                        {
                            card.ApplyUpdate(update);
                        }
                    });
                },
                cancellationToken: linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            // Expected when a newer translation supersedes the previous request.
        }
        finally
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _translationVersion) == version)
                {
                    IsTranslating = false;
                }
            });

            if (ReferenceEquals(_batchCts, linkedCts))
            {
                _batchCts = null;
            }

            linkedCts.Dispose();
        }
    }

    public async Task TranslateScreenshotAsync(
        byte[] pngBytes,
        string mimeType = "image/png",
        CancellationToken cancellationToken = default)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return;
        }

        CancelInFlightTranslations();

        var version = Interlocked.Increment(ref _translationVersion);
        var config = _appState.Config;
        var primaryVlmId = config.PrimaryVlmProviderId;

        var vlmProvider = string.IsNullOrWhiteSpace(primaryVlmId)
            ? null
            : config.Providers.FirstOrDefault(p =>
                string.Equals(p.Id, primaryVlmId, StringComparison.OrdinalIgnoreCase));

        // Review Focus #3: show a clear localized guidance banner without throwing or invoking any adapter.
        if (vlmProvider is null || !vlmProvider.IsEnabled)
        {
            var guidance = _appState.Localization.GetString("Screenshot.NoPrimaryVlm");
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _translationVersion) != version)
                {
                    return;
                }

                IsTranslating = false;
                Cards.Clear();
                ScreenshotNotice = guidance;
            });
            return;
        }

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _batchCts = linkedCts;

        var sourceLang = SourceLanguage;
        var targetLang = TargetLanguage;
        var sceneId = SelectedSceneId;

        var (_, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            null,
            sourceLang,
            targetLang,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        var imageCopy = pngBytes.ToArray();
        var effectiveMimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType;

        TranslationCardViewModel? screenshotCard = null;

        _uiDispatcher.Post(() =>
        {
            if (Volatile.Read(ref _translationVersion) != version)
            {
                return;
            }

            ScreenshotNotice = null;
            EffectiveTargetLanguage = effectiveTarget;
            HasEnabledProviders = true;
            IsTranslating = true;

            Cards.Clear();
            screenshotCard = new TranslationCardViewModel(
                providerId: vlmProvider.Id,
                presetId: vlmProvider.PresetId,
                displayName: vlmProvider.DisplayName,
                model: vlmProvider.Model,
                sortOrder: vlmProvider.SortOrder,
                clipboardService: _clipboardService,
                ttsService: _ttsService,
                retryHandler: _ => TranslateScreenshotAsync(imageCopy, effectiveMimeType),
                targetLanguage: effectiveTarget,
                ttsOrchestrator: _ttsOrchestrator);
            Cards.Add(screenshotCard);
        });

        try
        {
            await _translationPipeline.TranslateImageAsync(
                imageBytes: imageCopy,
                mimeType: effectiveMimeType,
                promptText: null,
                sourceLanguage: sourceLang,
                targetLanguage: targetLang,
                sceneId: sceneId,
                onUpdate: update =>
                {
                    _uiDispatcher.Post(() =>
                    {
                        if (Volatile.Read(ref _translationVersion) != version)
                        {
                            return;
                        }

                        screenshotCard?.ApplyUpdate(update);
                    });
                },
                cancellationToken: linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            // Expected when superseded by a newer translation request.
        }
        finally
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _translationVersion) == version)
                {
                    IsTranslating = false;
                }
            });

            if (ReferenceEquals(_batchCts, linkedCts))
            {
                _batchCts = null;
            }

            linkedCts.Dispose();
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RetryCardAsync(TranslationCardViewModel? card, CancellationToken cancellationToken = default)
    {
        if (card is null || string.IsNullOrWhiteSpace(SourceText))
        {
            return;
        }

        var batchVersion = Volatile.Read(ref _translationVersion);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        if (_cardRetryCts.TryGetValue(card.ProviderId, out var existingCts))
        {
            try
            {
                existingCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by the earlier retry's finally block.
            }
        }

        _cardRetryCts[card.ProviderId] = linkedCts;

        var config = _appState.Config;
        var (_, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            SourceText,
            SourceLanguage,
            TargetLanguage,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        _uiDispatcher.Post(() =>
        {
            if (Volatile.Read(ref _translationVersion) != batchVersion)
            {
                return;
            }

            card.ResetForRetry(effectiveTarget);
        });

        var request = new TranslationRequest(
            SourceText: SourceText,
            SourceLanguage: SourceLanguage,
            TargetLanguage: TargetLanguage,
            SceneId: SelectedSceneId,
            SaveToHistory: false);

        try
        {
            await _translationPipeline.TranslateProviderAsync(
                card.ProviderId,
                request,
                onUpdate: update =>
                {
                    _uiDispatcher.Post(() =>
                    {
                        if (Volatile.Read(ref _translationVersion) != batchVersion)
                        {
                            return;
                        }

                        card.ApplyUpdate(update);
                    });
                },
                cancellationToken: linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            // Superseded by another retry or a full re-translation.
        }
        finally
        {
            if (_cardRetryCts.TryGetValue(card.ProviderId, out var current) && ReferenceEquals(current, linkedCts))
            {
                _cardRetryCts.TryRemove(card.ProviderId, out _);
            }

            linkedCts.Dispose();
        }
    }

    [RelayCommand]
    private void SwapLanguages()
    {
        if (LanguageCode.IsAuto(SourceLanguage) && LanguageCode.IsAuto(TargetLanguage))
        {
            return;
        }

        var currentSource = SourceLanguage;
        var currentTarget = TargetLanguage;

        if (LanguageCode.IsAuto(currentSource))
        {
            var detected = LanguageDetector.Detect(SourceText);
            SourceLanguage = currentTarget;
            TargetLanguage = LanguageCode.IsAuto(detected) ? LanguageCode.Auto : detected;
            return;
        }

        SourceLanguage = currentTarget;
        TargetLanguage = currentSource;
    }

    [RelayCommand]
    private void ClearSource()
    {
        CancelPendingDebounce();
        CancelInFlightTranslations();
        Interlocked.Increment(ref _translationVersion);
        IsTranslating = false;
        ScreenshotNotice = null;
        _suppressAutoTranslate = true;
        try
        {
            SourceText = string.Empty;
        }
        finally
        {
            _suppressAutoTranslate = false;
        }

        DetectedLanguageLabel = "AUTO";
        Cards.Clear();
    }

    [RelayCommand]
    private async Task CopySourceAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(SourceText))
        {
            return;
        }

        await _clipboardService.SetTextAsync(SourceText, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SpeakSourceAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(SourceText))
        {
            return;
        }

        var lang = LanguageCode.IsAuto(SourceLanguage)
            ? LanguageDetector.Detect(SourceText)
            : SourceLanguage;

        await _ttsOrchestrator.SpeakAsync(SourceText, lang, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private void ToggleTopmost()
    {
        IsTopmost = !IsTopmost;
    }

    [RelayCommand]
    private void SelectScene(string? sceneId)
    {
        if (!string.IsNullOrWhiteSpace(sceneId))
        {
            SelectedSceneId = sceneId;
        }
    }

    [RelayCommand]
    private void RequestScreenshotTranslate()
    {
        ScreenshotTranslateRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestOpenHistory()
    {
        OpenHistoryRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestOpenSettings()
    {
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestOpenHotkeysSettings()
    {
        if (OpenHotkeysSettingsRequested is not null)
        {
            OpenHotkeysSettingsRequested.Invoke(this, EventArgs.Empty);
            return;
        }

        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void DismissHotkeyConflictNotice()
    {
        _failedHotkeyGestures = [];
        HotkeyConflictNotice = null;
    }

    public void ReportHotkeyConflicts(IReadOnlyList<string>? failedGestures)
    {
        var normalized = failedGestures is null
            ? []
            : failedGestures
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Select(g => g.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        _uiDispatcher.Post(() =>
        {
            _failedHotkeyGestures = normalized;
            HotkeyConflictNotice = FormatHotkeyConflictNotice(normalized);
        });
    }

    public void RestoreFromHistory(AITranslate.Core.History.HistoryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        _uiDispatcher.Post(() =>
        {
            CancelPendingDebounce();
            SourceLanguage = string.IsNullOrWhiteSpace(record.SourceLang)
                ? LanguageCode.Auto
                : LanguageCode.Normalize(record.SourceLang);
            TargetLanguage = string.IsNullOrWhiteSpace(record.TargetLang)
                ? LanguageCode.Auto
                : LanguageCode.Normalize(record.TargetLang);

            _suppressAutoTranslate = true;
            try
            {
                SourceText = record.SourceText;
            }
            finally
            {
                _suppressAutoTranslate = false;
            }

            var sceneChanged = !string.IsNullOrWhiteSpace(record.SceneId)
                && !string.Equals(SelectedSceneId, record.SceneId, StringComparison.OrdinalIgnoreCase)
                && Scenes.Any(s => string.Equals(s.Id, record.SceneId, StringComparison.OrdinalIgnoreCase));

            if (sceneChanged)
            {
                SelectedSceneId = record.SceneId;
            }
            else if (!string.IsNullOrWhiteSpace(SourceText))
            {
                ActiveTranslationTask = TranslateCommand.ExecuteAsync(null);
            }
        });
    }

    private void OnAppConfigChanged(object? sender, AppConfig updatedConfig)
    {
        _uiDispatcher.Post(() =>
        {
            HasEnabledProviders = !_appState.NeedsOnboarding;
            if (HasScreenshotNotice
                && !string.IsNullOrWhiteSpace(updatedConfig.PrimaryVlmProviderId)
                && updatedConfig.Providers.Any(p =>
                    p.IsEnabled && string.Equals(p.Id, updatedConfig.PrimaryVlmProviderId, StringComparison.OrdinalIgnoreCase)))
            {
                ScreenshotNotice = null;
            }
            SyncScenesFromConfig(updatedConfig);

            if (!Scenes.Any(s => string.Equals(s.Id, SelectedSceneId, StringComparison.OrdinalIgnoreCase)))
            {
                SelectedSceneId = ResolveInitialSceneId(updatedConfig);
            }

            if (_failedHotkeyGestures.Count > 0)
            {
                HotkeyConflictNotice = FormatHotkeyConflictNotice(_failedHotkeyGestures);
            }
        });
    }

    private void SyncScenesFromConfig(AppConfig config)
    {
        var sourceScenes = config.Scenes.Count > 0
            ? config.Scenes
            : AppStateService.CreateDefaultScenes();

        Scenes.Clear();
        foreach (var scene in sourceScenes)
        {
            Scenes.Add(scene);
        }
    }

    private string ResolveInitialSceneId(AppConfig config)
    {
        var sourceScenes = config.Scenes.Count > 0 ? config.Scenes : Scenes.ToList();
        var defaultScene = sourceScenes.FirstOrDefault(s => s.IsDefault) ?? sourceScenes.FirstOrDefault();
        return defaultScene?.Id ?? "translate";
    }

    private void UpdateLanguageDetectionPreview(string? text)
    {
        var config = _appState.Config;
        var (detectedSource, effectiveTarget) = LanguageDetector.ResolveTargetLanguage(
            text,
            SourceLanguage,
            TargetLanguage,
            config.PrimaryLanguage,
            config.SecondaryLanguage);

        DetectedLanguageLabel = FormatLanguageBadge(detectedSource);
        EffectiveTargetLanguage = effectiveTarget;
    }

    private LanguageOption? FindLanguageOption(string code) =>
        LanguageOptions.FirstOrDefault(o => string.Equals(o.Code, code, StringComparison.OrdinalIgnoreCase));

    private static string FormatLanguageBadge(string languageCode)
    {
        if (LanguageCode.IsAuto(languageCode))
        {
            return "AUTO";
        }

        return languageCode.ToUpperInvariant();
    }

    private void ScheduleDebouncedAutoTranslate(string value)
    {
        CancelPendingDebounce();

        if (!_isInitialized || _suppressAutoTranslate || !_appState.Config.AutoTranslate || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var delayMs = JsonConfigStore.NormalizeAutoTranslateDebounceMs(_appState.Config.AutoTranslateDebounceMs);
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _debounceCts, cts);
        CancelCtsSafe(previous);

        _ = RunDebouncedTranslateAsync(delayMs, cts);
    }

    private async Task RunDebouncedTranslateAsync(int delayMs, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
            if (cts.IsCancellationRequested || !_appState.Config.AutoTranslate)
            {
                return;
            }

            _uiDispatcher.Post(() =>
            {
                if (cts.IsCancellationRequested || !_appState.Config.AutoTranslate || string.IsNullOrWhiteSpace(SourceText))
                {
                    return;
                }

                ActiveTranslationTask = TranslateCommand.ExecuteAsync(null);
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled by further typing, ClearSource, or manual TranslateCommand.
        }
        finally
        {
            Interlocked.CompareExchange(ref _debounceCts, null, cts);
            cts.Dispose();
        }
    }

    private void CancelPendingDebounce()
    {
        var previous = Interlocked.Exchange(ref _debounceCts, null);
        CancelCtsSafe(previous);
    }

    private string? FormatHotkeyConflictNotice(IReadOnlyList<string> failedGestures)
    {
        if (failedGestures.Count == 0)
        {
            return null;
        }

        var template = _appState.Localization.GetString("Main.HotkeyConflictBanner");
        var joined = string.Join(", ", failedGestures);
        return template.Contains("{0}", StringComparison.Ordinal)
            ? string.Format(CultureInfo.CurrentCulture, template, joined)
            : $"{template} {joined}";
    }

    private static void CancelCtsSafe(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }
    }

    private void CancelInFlightTranslations()
    {
        var previous = Interlocked.Exchange(ref _batchCts, null);
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by completing task.
            }
        }

        foreach (var key in _cardRetryCts.Keys.ToArray())
        {
            if (_cardRetryCts.TryRemove(key, out var cts))
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }
            }
        }
    }
}
