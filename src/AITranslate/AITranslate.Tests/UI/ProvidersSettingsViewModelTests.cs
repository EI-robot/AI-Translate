using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Registry;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class ProvidersSettingsViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public ProvidersSettingsViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-providers-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "config.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }

    private async Task<(AppStateService AppState, JsonConfigStore Store, LocalizationService Localization)> CreateAppStateAsync(
        IUiDispatcher? dispatcher = null)
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization, dispatcher ?? new InlineUiDispatcher());
        await appState.LoadAsync();
        return (appState, store, localization);
    }

    [Fact]
    public async Task SetPrimaryVlmCommand_SetsPrimaryVlmProviderId_AndClearsPreviousPrimary()
    {
        var (appState, store, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, ["gpt-4o-mini"])]);
        var vm = new ProvidersSettingsViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var providerA = vm.Providers.Single(p => p.Id == "gemini");
        var providerB = vm.Providers.Single(p => p.Id == "openai");

        await vm.SetPrimaryVlmCommand.ExecuteAsync(providerA);
        Assert.Equal("gemini", appState.Config.PrimaryVlmProviderId);
        Assert.True(providerA.IsPrimaryVlm);
        Assert.False(providerB.IsPrimaryVlm);

        await vm.SetPrimaryVlmCommand.ExecuteAsync(providerB);
        Assert.Equal("openai", appState.Config.PrimaryVlmProviderId);
        Assert.False(providerA.IsPrimaryVlm);
        Assert.True(providerB.IsPrimaryVlm);
        Assert.Single(vm.Providers, p => p.IsPrimaryVlm);

        var persisted = await store.LoadAsync();
        Assert.Equal("openai", persisted.PrimaryVlmProviderId);

        // Unchecking Primary VLM clears AppConfig.PrimaryVlmProviderId.
        providerB.IsPrimaryVlm = false;
        Assert.Null(appState.Config.PrimaryVlmProviderId);
        Assert.DoesNotContain(vm.Providers, p => p.IsPrimaryVlm);
    }

    [Fact]
    public async Task MoveUpAndMoveDown_RenumberSortOrderContiguously_PersistAndFireConfigChanged()
    {
        var (appState, store, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, [])]);
        var vm = new ProvidersSettingsViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var configChangedCount = 0;
        appState.ConfigChanged += (_, _) => configChangedCount++;

        var originalFirstId = vm.Providers[0].Id;
        var originalSecondId = vm.Providers[1].Id;
        var originalThirdId = vm.Providers[2].Id;

        // Move second provider up -> swaps index 1 and 0.
        await vm.MoveUpCommand.ExecuteAsync(vm.Providers[1]);

        Assert.Equal(originalSecondId, vm.Providers[0].Id);
        Assert.Equal(originalFirstId, vm.Providers[1].Id);
        Assert.Equal(originalThirdId, vm.Providers[2].Id);
        Assert.Equal(Enumerable.Range(0, vm.Providers.Count), vm.Providers.Select(p => p.SortOrder));
        Assert.Equal(Enumerable.Range(0, appState.Config.Providers.Count), appState.Config.Providers.Select(p => p.SortOrder));
        Assert.Equal(1, configChangedCount);

        var persistedAfterUp = await store.LoadAsync();
        Assert.Equal(originalSecondId, persistedAfterUp.Providers.OrderBy(p => p.SortOrder).First().Id);
        Assert.Equal(Enumerable.Range(0, persistedAfterUp.Providers.Count), persistedAfterUp.Providers.OrderBy(p => p.SortOrder).Select(p => p.SortOrder));

        // Move index 0 down -> restores original order.
        await vm.MoveDownCommand.ExecuteAsync(vm.Providers[0]);

        Assert.Equal(originalFirstId, vm.Providers[0].Id);
        Assert.Equal(originalSecondId, vm.Providers[1].Id);
        Assert.Equal(Enumerable.Range(0, vm.Providers.Count), vm.Providers.Select(p => p.SortOrder));
        Assert.Equal(2, configChangedCount);

        // Boundary moves are safe no-ops.
        await vm.MoveUpCommand.ExecuteAsync(vm.Providers[0]);
        await vm.MoveDownCommand.ExecuteAsync(vm.Providers[^1]);
        Assert.Equal(2, configChangedCount);
    }

    [Fact]
    public async Task RefreshModelsCommand_PopulatesAvailableModelsFromGateway()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([
            new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, ["gpt-4.1", "gpt-4o-mini", "o4-mini-high"])
        ]);
        var vm = new ProvidersSettingsViewModel(appState, gateway, localization, new InlineUiDispatcher());

        vm.SelectedProvider = vm.Providers.Single(p => p.Id == "openai");

        await vm.RefreshModelsCommand.ExecuteAsync(null);

        Assert.Contains("gpt-4.1", vm.SelectedProvider.AvailableModels);
        Assert.Contains("o4-mini-high", vm.SelectedProvider.AvailableModels);
        Assert.False(vm.IsRefreshingModels);
    }

    [Fact]
    public async Task TestConnectionCommand_SetsLiveLatencyBadgeOnSuccess_AndErrorOnFailure()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var successGateway = new LlmGateway([
            new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, ["deepseek-chat"])
        ]);
        var vm = new ProvidersSettingsViewModel(appState, successGateway, localization, new InlineUiDispatcher());
        vm.SelectedProvider = vm.Providers.Single(p => p.Id == "deepseek");

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(vm.TestSucceeded);
        Assert.NotNull(vm.LastLatencyMs);
        Assert.StartsWith("✓", vm.TestStatusMessage, StringComparison.Ordinal);
        Assert.Contains("ms", vm.TestStatusMessage, StringComparison.OrdinalIgnoreCase);

        var failGateway = new LlmGateway([
            new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, exceptionToThrow: new HttpRequestException("401 Unauthorized"))
        ]);
        var failVm = new ProvidersSettingsViewModel(appState, failGateway, localization, new InlineUiDispatcher());
        failVm.SelectedProvider = failVm.Providers.Single(p => p.Id == "deepseek");

        await failVm.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(failVm.TestSucceeded);
        Assert.Contains("401 Unauthorized", failVm.TestStatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAndRefreshModels_IgnoreStaleResults_WhenSelectedProviderChangesMidFlight()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var gate = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new LlmGateway([new DeferredProtocolAdapter(LlmProtocolKind.OpenAICompatible, gate.Task)]);
        var vm = new ProvidersSettingsViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var deepseek = vm.Providers.Single(p => p.Id == "deepseek");
        var openai = vm.Providers.Single(p => p.Id == "openai");

        vm.SelectedProvider = deepseek;
        var testTask = vm.TestConnectionCommand.ExecuteAsync(null);
        var refreshTask = vm.RefreshModelsCommand.ExecuteAsync(null);

        // Change selected provider before gateway responds.
        vm.SelectedProvider = openai;

        gate.SetResult(["stale-model-x"]);
        await Task.WhenAll(testTask, refreshTask);

        Assert.Null(vm.TestSucceeded);
        Assert.Equal(string.Empty, vm.TestStatusMessage);
        Assert.False(vm.IsTesting);
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("stale-model-x", openai.AvailableModels);
        Assert.DoesNotContain("stale-model-x", deepseek.AvailableModels);
    }

    [Fact]
    public async Task AddDuplicateAndDeleteCustomProvider_MaintainListAndSortOrder()
    {
        var (appState, store, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, [])]);
        var vm = new ProvidersSettingsViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var initialCount = vm.Providers.Count;

        // Add custom provider -> appended and selected.
        await vm.AddCustomProviderCommand.ExecuteAsync(null);
        Assert.Equal(initialCount + 1, vm.Providers.Count);
        Assert.NotNull(vm.SelectedProvider);
        Assert.True(vm.SelectedProvider!.IsCustom);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, vm.SelectedProvider.Protocol);
        Assert.Equal(vm.Providers[^1].Id, vm.SelectedProvider.Id);

        var addedCustom = vm.SelectedProvider;

        // Built-in provider cannot be deleted.
        var builtIn = vm.Providers.Single(p => p.Id == "deepseek");
        await vm.DeleteCustomProviderCommand.ExecuteAsync(builtIn);
        Assert.Contains(vm.Providers, p => p.Id == "deepseek");

        // Duplicate built-in provider -> creates custom copy and selects it.
        vm.SelectedProvider = builtIn;
        await vm.DuplicateProviderCommand.ExecuteAsync(builtIn);
        Assert.Equal(initialCount + 2, vm.Providers.Count);
        Assert.NotNull(vm.SelectedProvider);
        Assert.True(vm.SelectedProvider!.IsCustom);
        Assert.Contains("DeepSeek", vm.SelectedProvider.DisplayName, StringComparison.Ordinal);

        // Delete custom provider -> removes it and renumbers SortOrder contiguously.
        await vm.SetPrimaryVlmCommand.ExecuteAsync(addedCustom);
        Assert.Equal(addedCustom.Id, appState.Config.PrimaryVlmProviderId);

        await vm.DeleteCustomProviderCommand.ExecuteAsync(addedCustom);
        Assert.DoesNotContain(vm.Providers, p => p.Id == addedCustom.Id);
        Assert.Null(appState.Config.PrimaryVlmProviderId);
        Assert.Equal(Enumerable.Range(0, vm.Providers.Count), vm.Providers.Select(p => p.SortOrder));

        var persisted = await store.LoadAsync();
        Assert.Equal(vm.Providers.Count, persisted.Providers.Count);
    }

    [Fact]
    public async Task SettingsWindowViewModel_DefaultsToModelsTab_AndSwitchesTabsCleanly()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, [])]);
        var vm = new SettingsWindowViewModel(appState, gateway, localization, new InlineUiDispatcher());

        Assert.Equal(SettingsTab.Models, vm.SelectedTab);
        Assert.True(vm.IsModelsTab);
        Assert.False(vm.IsGeneralTab);
        Assert.NotNull(vm.Providers);

        vm.SelectTabCommand.Execute(SettingsTab.General);
        Assert.Equal(SettingsTab.General, vm.SelectedTab);
        Assert.True(vm.IsGeneralTab);
        Assert.False(vm.IsModelsTab);

        vm.SelectTabCommand.Execute(SettingsTab.About);
        Assert.Equal(SettingsTab.About, vm.SelectedTab);
        Assert.True(vm.IsAboutTab);
    }

    private sealed class DeferredProtocolAdapter : ILlmProtocolAdapter
    {
        private readonly LlmProtocolKind _protocol;
        private readonly Task<IReadOnlyList<string>> _modelsTask;

        public DeferredProtocolAdapter(LlmProtocolKind protocol, Task<IReadOnlyList<string>> modelsTask)
        {
            _protocol = protocol;
            _modelsTask = modelsTask;
        }

        public bool CanHandle(LlmProtocolKind protocol) => protocol == _protocol;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public async IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
            ProviderConfig provider,
            byte[] imageBytes,
            string mimeType,
            IReadOnlyList<ChatMessageItem> messages,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(
            ProviderConfig provider,
            CancellationToken cancellationToken = default) => _modelsTask;
    }

    private sealed class FakeProtocolAdapter : ILlmProtocolAdapter
    {
        private readonly LlmProtocolKind _protocol;
        private readonly IReadOnlyList<string> _models;
        private readonly Exception? _exception;

        public FakeProtocolAdapter(
            LlmProtocolKind protocol,
            IReadOnlyList<string>? models = null,
            Exception? exceptionToThrow = null)
        {
            _protocol = protocol;
            _models = models ?? [];
            _exception = exceptionToThrow;
        }

        public bool CanHandle(LlmProtocolKind protocol) => protocol == _protocol;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public async IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
            ProviderConfig provider,
            byte[] imageBytes,
            string mimeType,
            IReadOnlyList<ChatMessageItem> messages,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(
            ProviderConfig provider,
            CancellationToken cancellationToken = default)
        {
            if (_exception is not null)
            {
                return Task.FromException<IReadOnlyList<string>>(_exception);
            }

            return Task.FromResult(_models);
        }
    }
}
