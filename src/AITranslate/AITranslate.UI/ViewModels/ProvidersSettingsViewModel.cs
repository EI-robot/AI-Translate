using System.Collections.ObjectModel;
using AITranslate.Core.Models;
using AITranslate.LLM;
using AITranslate.LLM.Registry;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed partial class ProvidersSettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppStateService _appState;
    private readonly LlmGateway _llmGateway;
    private readonly LocalizationService _localization;
    private readonly IUiDispatcher _uiDispatcher;

    private int _testRequestVersion;
    private int _refreshRequestVersion;
    private CancellationTokenSource? _testCts;
    private CancellationTokenSource? _refreshCts;

    public ProvidersSettingsViewModel(
        AppStateService appState,
        LlmGateway llmGateway,
        LocalizationService localization,
        IUiDispatcher uiDispatcher)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _llmGateway = llmGateway ?? throw new ArgumentNullException(nameof(llmGateway));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        ProtocolOptions = Enum.GetValues<LlmProtocolKind>();
        Providers = new ObservableCollection<ProviderItemViewModel>();

        LoadProvidersFromConfig();
    }

    public IReadOnlyList<LlmProtocolKind> ProtocolOptions { get; }

    public ObservableCollection<ProviderItemViewModel> Providers { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProvider))]
    private ProviderItemViewModel? _selectedProvider;

    [ObservableProperty]
    private bool _isTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTestSucceeded))]
    [NotifyPropertyChangedFor(nameof(IsTestFailed))]
    private bool? _testSucceeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestStatus))]
    private string _testStatusMessage = string.Empty;

    [ObservableProperty]
    private long? _lastLatencyMs;

    [ObservableProperty]
    private bool _isRefreshingModels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRefreshStatus))]
    private string _refreshStatusMessage = string.Empty;

    public bool HasSelectedProvider => SelectedProvider is not null;

    public bool HasTestStatus => !string.IsNullOrWhiteSpace(TestStatusMessage);

    public bool HasRefreshStatus => !string.IsNullOrWhiteSpace(RefreshStatusMessage);

    public bool IsTestSucceeded => TestSucceeded == true;

    public bool IsTestFailed => TestSucceeded == false;

    partial void OnSelectedProviderChanged(ProviderItemViewModel? value)
    {
        Interlocked.Increment(ref _testRequestVersion);
        Interlocked.Increment(ref _refreshRequestVersion);
        CancelInFlightOperation(ref _testCts);
        CancelInFlightOperation(ref _refreshCts);

        IsTesting = false;
        IsRefreshingModels = false;
        TestSucceeded = null;
        LastLatencyMs = null;
        TestStatusMessage = string.Empty;
        RefreshStatusMessage = string.Empty;
    }

    [RelayCommand]
    private async Task MoveUpAsync(ProviderItemViewModel? provider, CancellationToken cancellationToken = default)
    {
        var target = provider ?? SelectedProvider;
        if (target is null)
        {
            return;
        }

        var index = Providers.IndexOf(target);
        if (index <= 0)
        {
            return;
        }

        Providers.Move(index, index - 1);
        SyncConfigOrderAndSortNumbers();
        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task MoveDownAsync(ProviderItemViewModel? provider, CancellationToken cancellationToken = default)
    {
        var target = provider ?? SelectedProvider;
        if (target is null)
        {
            return;
        }

        var index = Providers.IndexOf(target);
        if (index < 0 || index >= Providers.Count - 1)
        {
            return;
        }

        Providers.Move(index, index + 1);
        SyncConfigOrderAndSortNumbers();
        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task AddCustomProviderAsync(CancellationToken cancellationToken = default)
    {
        var customCount = Providers.Count(p => p.IsCustom) + 1;
        var config = BuiltInProviderRegistry.CreateCustomConfig(
            displayName: $"Custom OpenAI {customCount}",
            baseUrl: "https://api.openai.com/v1",
            model: "gpt-4o-mini",
            protocol: LlmProtocolKind.OpenAICompatible,
            apiKey: string.Empty,
            supportsVision: true,
            sortOrder: Providers.Count);

        var item = CreateItemViewModel(config, isPrimaryVlm: false);
        Providers.Add(item);
        SyncConfigOrderAndSortNumbers();
        SelectedProvider = item;

        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DuplicateProviderAsync(ProviderItemViewModel? provider, CancellationToken cancellationToken = default)
    {
        var source = provider ?? SelectedProvider;
        if (source is null)
        {
            return;
        }

        var copyConfig = new ProviderConfig
        {
            Id = $"custom-{Guid.NewGuid():N}",
            PresetId = BuiltInProviderRegistry.CustomPresetId,
            DisplayName = $"{source.DisplayName} (Copy)",
            Protocol = source.Protocol,
            BaseUrl = source.BaseUrl,
            ApiKey = source.ApiKey,
            Model = source.Model,
            AvailableModels = [.. source.AvailableModels],
            IsEnabled = source.IsEnabled,
            SortOrder = Providers.Count,
            SupportsVision = source.SupportsVision,
            Temperature = source.Temperature,
            SendTemperature = source.SendTemperature,
            ExtraBodyJson = string.IsNullOrWhiteSpace(source.ExtraBodyJson) ? null : source.ExtraBodyJson
        };

        var copyItem = CreateItemViewModel(copyConfig, isPrimaryVlm: false);
        Providers.Add(copyItem);
        SyncConfigOrderAndSortNumbers();
        SelectedProvider = copyItem;

        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DeleteCustomProviderAsync(ProviderItemViewModel? provider, CancellationToken cancellationToken = default)
    {
        var target = provider ?? SelectedProvider;
        if (target is null || !target.IsCustom)
        {
            return;
        }

        var index = Providers.IndexOf(target);
        if (index < 0)
        {
            return;
        }

        if (string.Equals(_appState.Config.PrimaryVlmProviderId, target.Id, StringComparison.OrdinalIgnoreCase))
        {
            _appState.Config.PrimaryVlmProviderId = null;
        }

        Providers.RemoveAt(index);
        SyncConfigOrderAndSortNumbers();

        if (ReferenceEquals(SelectedProvider, target))
        {
            SelectedProvider = Providers.Count > 0
                ? Providers[Math.Min(index, Providers.Count - 1)]
                : null;
        }

        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SetPrimaryVlmAsync(ProviderItemViewModel? provider, CancellationToken cancellationToken = default)
    {
        var target = provider ?? SelectedProvider;
        if (target is null)
        {
            return;
        }

        ApplyPrimaryVlmState(target, isPrimary: true);
        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshModelsAsync(CancellationToken cancellationToken = default)
    {
        var targetProvider = SelectedProvider;
        if (targetProvider is null)
        {
            return;
        }

        CancelInFlightOperation(ref _refreshCts);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCts = linkedCts;

        var requestVersion = Interlocked.Increment(ref _refreshRequestVersion);
        var snapshot = CloneConfig(targetProvider.Config);

        _uiDispatcher.Post(() =>
        {
            if (Volatile.Read(ref _refreshRequestVersion) != requestVersion || !ReferenceEquals(SelectedProvider, targetProvider))
            {
                return;
            }

            IsRefreshingModels = true;
            RefreshStatusMessage = _localization.GetString("Common.Loading");
        });

        try
        {
            var models = await _llmGateway.ListModelsAsync(snapshot, linkedCts.Token).ConfigureAwait(false);

            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _refreshRequestVersion) != requestVersion || !ReferenceEquals(SelectedProvider, targetProvider))
                {
                    return;
                }

                targetProvider.ReplaceAvailableModels(models);
                RefreshStatusMessage = $"✓ {models.Count}";
                _ = SaveConfigSafeAsync();
            });
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _refreshRequestVersion) == requestVersion && ReferenceEquals(SelectedProvider, targetProvider))
                {
                    RefreshStatusMessage = string.Empty;
                }
            });
        }
        catch (Exception ex)
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _refreshRequestVersion) != requestVersion || !ReferenceEquals(SelectedProvider, targetProvider))
                {
                    return;
                }

                RefreshStatusMessage = ex.Message;
            });
        }
        finally
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _refreshRequestVersion) == requestVersion)
                {
                    IsRefreshingModels = false;
                }
            });

            if (ReferenceEquals(_refreshCts, linkedCts))
            {
                Interlocked.CompareExchange(ref _refreshCts, null, linkedCts);
            }

            linkedCts.Dispose();
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var targetProvider = SelectedProvider;
        if (targetProvider is null)
        {
            return;
        }

        CancelInFlightOperation(ref _testCts);
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _testCts = linkedCts;

        var requestVersion = Interlocked.Increment(ref _testRequestVersion);
        var snapshot = CloneConfig(targetProvider.Config);

        _uiDispatcher.Post(() =>
        {
            if (Volatile.Read(ref _testRequestVersion) != requestVersion || !ReferenceEquals(SelectedProvider, targetProvider))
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
            var result = await _llmGateway.TestConnectionAsync(snapshot, linkedCts.Token).ConfigureAwait(false);

            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _testRequestVersion) != requestVersion || !ReferenceEquals(SelectedProvider, targetProvider))
                {
                    return;
                }

                LastLatencyMs = result.ElapsedMs;
                TestSucceeded = result.Success;

                if (result.Success)
                {
                    TestStatusMessage = $"✓ {result.ElapsedMs}ms";
                    if (result.Models is { Count: > 0 })
                    {
                        targetProvider.ReplaceAvailableModels(result.Models);
                    }
                }
                else
                {
                    TestStatusMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? _localization.GetString("Providers.TestFailed")
                        : result.ErrorMessage.Trim();
                }
            });
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            _uiDispatcher.Post(() =>
            {
                if (Volatile.Read(ref _testRequestVersion) == requestVersion && ReferenceEquals(SelectedProvider, targetProvider))
                {
                    TestSucceeded = null;
                    LastLatencyMs = null;
                    TestStatusMessage = string.Empty;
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

            if (ReferenceEquals(_testCts, linkedCts))
            {
                Interlocked.CompareExchange(ref _testCts, null, linkedCts);
            }

            linkedCts.Dispose();
        }
    }

    [RelayCommand]
    private async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SyncConfigOrderAndSortNumbers();
        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    private void LoadProvidersFromConfig()
    {
        var ordered = _appState.Config.Providers
            .OrderBy(p => p.SortOrder)
            .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var primaryVlmId = _appState.Config.PrimaryVlmProviderId;

        Providers.Clear();
        for (var i = 0; i < ordered.Count; i++)
        {
            var config = ordered[i];
            var isPrimary = !string.IsNullOrWhiteSpace(primaryVlmId) &&
                string.Equals(config.Id, primaryVlmId, StringComparison.OrdinalIgnoreCase);

            var item = CreateItemViewModel(config, isPrimary);
            item.UpdateSortOrder(i, ordered.Count);
            Providers.Add(item);
        }

        SelectedProvider = Providers.FirstOrDefault(p => p.IsEnabled) ?? Providers.FirstOrDefault();
    }

    private ProviderItemViewModel CreateItemViewModel(ProviderConfig config, bool isPrimaryVlm)
    {
        return new ProviderItemViewModel(
            config,
            isPrimaryVlm: isPrimaryVlm,
            onEnabledToggled: HandleProviderEnabledToggled,
            onPrimaryVlmToggled: HandleProviderPrimaryVlmToggled);
    }

    private void HandleProviderEnabledToggled(ProviderItemViewModel provider, bool isEnabled)
    {
        _ = SaveConfigSafeAsync();
    }

    private void HandleProviderPrimaryVlmToggled(ProviderItemViewModel provider, bool isPrimary)
    {
        ApplyPrimaryVlmState(provider, isPrimary);
        _ = SaveConfigSafeAsync();
    }

    private void ApplyPrimaryVlmState(ProviderItemViewModel provider, bool isPrimary)
    {
        if (isPrimary)
        {
            _appState.Config.PrimaryVlmProviderId = provider.Id;
            foreach (var item in Providers)
            {
                item.SetPrimaryVlmSilent(ReferenceEquals(item, provider));
            }
        }
        else
        {
            if (string.Equals(_appState.Config.PrimaryVlmProviderId, provider.Id, StringComparison.OrdinalIgnoreCase))
            {
                _appState.Config.PrimaryVlmProviderId = null;
            }

            provider.SetPrimaryVlmSilent(false);
        }
    }

    private void SyncConfigOrderAndSortNumbers()
    {
        var count = Providers.Count;
        _appState.Config.Providers.Clear();

        for (var i = 0; i < count; i++)
        {
            var item = Providers[i];
            item.UpdateSortOrder(i, count);
            _appState.Config.Providers.Add(item.Config);
        }
    }

    private async Task SaveConfigSafeAsync()
    {
        try
        {
            await _appState.SaveConfigAsync().ConfigureAwait(false);
        }
        catch
        {
            // Avoid unobserved task exceptions on fire-and-forget toggle saves.
        }
    }

    private static ProviderConfig CloneConfig(ProviderConfig source) => new()
    {
        Id = source.Id,
        PresetId = source.PresetId,
        DisplayName = source.DisplayName,
        Protocol = source.Protocol,
        BaseUrl = source.BaseUrl,
        ApiKey = source.ApiKey,
        Model = source.Model,
        AvailableModels = [.. source.AvailableModels],
        IsEnabled = source.IsEnabled,
        SortOrder = source.SortOrder,
        SupportsVision = source.SupportsVision,
        Temperature = source.Temperature,
        SendTemperature = source.SendTemperature,
        ExtraBodyJson = source.ExtraBodyJson
    };

    public void Dispose()
    {
        CancelInFlightOperation(ref _testCts);
        CancelInFlightOperation(ref _refreshCts);
    }

    private static void CancelInFlightOperation(ref CancellationTokenSource? field)
    {
        var previous = Interlocked.Exchange(ref field, null);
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
            // Already disposed by the completing operation's finally block.
        }
    }
}
