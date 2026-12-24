using System.Collections.ObjectModel;
using AITranslate.Core.Models;
using AITranslate.LLM;
using AITranslate.LLM.Registry;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed partial class OnboardingViewModel : ObservableObject, IDisposable
{
    private static readonly string[] FeaturedPresetIds =
    [
        "deepseek",
        "gemini",
        "claude",
        "openai",
        "ollama"
    ];

    private readonly AppStateService _appState;
    private readonly LlmGateway _llmGateway;
    private readonly LocalizationService _localization;
    private readonly IUiDispatcher _uiDispatcher;
    private int _testRequestVersion;
    private CancellationTokenSource? _testCts;

    public OnboardingViewModel(
        AppStateService appState,
        LlmGateway llmGateway,
        LocalizationService localization,
        IUiDispatcher uiDispatcher)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _llmGateway = llmGateway ?? throw new ArgumentNullException(nameof(llmGateway));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        var presets = FeaturedPresetIds
            .Select(BuiltInProviderRegistry.FindById)
            .Where(p => p is not null)
            .Cast<ProviderPreset>()
            .ToArray();

        if (presets.Length == 0)
        {
            throw new InvalidOperationException("No featured provider presets were found in BuiltInProviderRegistry.");
        }

        FeaturedPresets = presets;
        RecommendedModels = new ObservableCollection<string>();

        _selectedPreset = presets[0];
        ApplyPresetDefaults(_selectedPreset);
    }

    public IReadOnlyList<ProviderPreset> FeaturedPresets { get; }

    public ObservableCollection<string> RecommendedModels { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApiKeyRequired))]
    private ProviderPreset _selectedPreset;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _baseUrl = string.Empty;

    [ObservableProperty]
    private string _selectedModel = string.Empty;

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    private bool? _testSucceeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestStatus))]
    private string _testStatusMessage = string.Empty;

    [ObservableProperty]
    private long? _lastLatencyMs;

    [ObservableProperty]
    private bool _isSaving;

    public bool IsApiKeyRequired => SelectedPreset.Protocol != LlmProtocolKind.Ollama;

    public bool HasTestStatus => !string.IsNullOrWhiteSpace(TestStatusMessage);

    public event EventHandler? OnboardingCompleted;

    partial void OnSelectedPresetChanged(ProviderPreset value)
    {
        Interlocked.Increment(ref _testRequestVersion);
        CancelInFlightTest();
        IsTesting = false;
        ApplyPresetDefaults(value);
        ClearTestStatus();
    }

    [RelayCommand]
    private void SelectPreset(ProviderPreset? preset)
    {
        if (preset is not null)
        {
            SelectedPreset = preset;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        CancelInFlightTest();
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _testCts = linkedCts;

        var targetPreset = SelectedPreset;
        var requestVersion = Interlocked.Increment(ref _testRequestVersion);
        var candidate = BuildCandidateConfig();

        _uiDispatcher.Post(() =>
        {
            if (Volatile.Read(ref _testRequestVersion) != requestVersion || !ReferenceEquals(SelectedPreset, targetPreset))
            {
                return;
            }

            IsTesting = true;
            TestSucceeded = null;
            LastLatencyMs = null;
            TestStatusMessage = _localization.GetString("Common.Loading");
        });

        try
        {
            var result = await _llmGateway.TestConnectionAsync(candidate, linkedCts.Token).ConfigureAwait(false);

            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _testRequestVersion) != requestVersion || !ReferenceEquals(SelectedPreset, targetPreset))
                {
                    return;
                }

                LastLatencyMs = result.ElapsedMs;
                TestSucceeded = result.Success;

                if (result.Success)
                {
                    var prefix = _localization.GetString("Onboarding.TestSuccess");
                    TestStatusMessage = $"{prefix} ({result.ElapsedMs} ms)";

                    if (result.Models is { Count: > 0 })
                    {
                        foreach (var model in result.Models)
                        {
                            if (!string.IsNullOrWhiteSpace(model) &&
                                !RecommendedModels.Contains(model, StringComparer.OrdinalIgnoreCase))
                            {
                                RecommendedModels.Add(model);
                            }
                        }
                    }
                }
                else
                {
                    var prefix = _localization.GetString("Onboarding.TestFailed");
                    var detail = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? "Unknown error"
                        : result.ErrorMessage.Trim();
                    TestStatusMessage = $"{prefix}: {detail}";
                }
            });
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _testRequestVersion) == requestVersion && ReferenceEquals(SelectedPreset, targetPreset))
                {
                    ClearTestStatus();
                }
            });
        }
        finally
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _testRequestVersion) == requestVersion)
                {
                    IsTesting = false;
                }
            });

            Interlocked.CompareExchange(ref _testCts, null, linkedCts);
            linkedCts.Dispose();
        }
    }

    [RelayCommand]
    private async Task CompleteOnboardingAsync(CancellationToken cancellationToken = default)
    {
        if (IsSaving)
        {
            return;
        }

        _uiDispatcher.Post(() => IsSaving = true);

        try
        {
            var preset = SelectedPreset;
            var effectiveBaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? preset.DefaultBaseUrl : BaseUrl.Trim();
            var effectiveModel = string.IsNullOrWhiteSpace(SelectedModel) ? preset.DefaultModel : SelectedModel.Trim();
            var effectiveApiKey = ApiKey?.Trim() ?? string.Empty;

            var existing = _appState.Config.Providers.FirstOrDefault(
                p => string.Equals(p.Id, preset.Id, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                existing = new ProviderConfig
                {
                    Id = preset.Id,
                    PresetId = preset.Id,
                    DisplayName = preset.DisplayName,
                    Protocol = preset.Protocol,
                    SortOrder = _appState.Config.Providers.Count,
                    SupportsVision = preset.SupportsVision,
                    AvailableModels = [.. preset.RecommendedModels]
                };
                _appState.Config.Providers.Add(existing);
            }

            existing.BaseUrl = effectiveBaseUrl;
            existing.ApiKey = effectiveApiKey;
            existing.Model = effectiveModel;
            existing.IsEnabled = true;

            if (!string.IsNullOrWhiteSpace(effectiveModel) &&
                !existing.AvailableModels.Contains(effectiveModel, StringComparer.OrdinalIgnoreCase))
            {
                existing.AvailableModels.Insert(0, effectiveModel);
            }

            await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);

            _uiDispatcher.Post(() => OnboardingCompleted?.Invoke(this, EventArgs.Empty));
        }
        finally
        {
            _uiDispatcher.Post(() => IsSaving = false);
        }
    }

    [RelayCommand]
    private void Skip()
    {
        OnboardingCompleted?.Invoke(this, EventArgs.Empty);
    }

    private ProviderConfig BuildCandidateConfig()
    {
        var preset = SelectedPreset;
        return new ProviderConfig
        {
            Id = preset.Id,
            PresetId = preset.Id,
            DisplayName = preset.DisplayName,
            Protocol = preset.Protocol,
            BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? preset.DefaultBaseUrl : BaseUrl.Trim(),
            ApiKey = ApiKey?.Trim() ?? string.Empty,
            Model = string.IsNullOrWhiteSpace(SelectedModel) ? preset.DefaultModel : SelectedModel.Trim(),
            SupportsVision = preset.SupportsVision,
            IsEnabled = true
        };
    }

    private void ApplyPresetDefaults(ProviderPreset preset)
    {
        BaseUrl = preset.DefaultBaseUrl;
        SelectedModel = preset.DefaultModel;

        RecommendedModels.Clear();
        foreach (var model in preset.RecommendedModels)
        {
            RecommendedModels.Add(model);
        }
    }

    private void ClearTestStatus()
    {
        TestSucceeded = null;
        LastLatencyMs = null;
        TestStatusMessage = string.Empty;
    }

    private void CancelInFlightTest()
    {
        var previous = Interlocked.Exchange(ref _testCts, null);
        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by completing task.
        }
    }

    public void Dispose()
    {
        CancelInFlightTest();
    }
}
