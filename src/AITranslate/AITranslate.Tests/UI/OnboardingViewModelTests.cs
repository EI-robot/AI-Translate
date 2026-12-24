using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Registry;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class OnboardingViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public OnboardingViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-onboarding-tests-{Guid.NewGuid():N}");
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

    [Fact]
    public async Task AppStateService_NeedsOnboarding_IsTrueOnFreshDefaultConfigs()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);

        await appState.LoadAsync();

        Assert.NotEmpty(appState.Config.Providers);
        Assert.All(appState.Config.Providers, p => Assert.False(p.IsEnabled));
        Assert.True(appState.NeedsOnboarding);
        Assert.Equal("System", appState.Config.ThemeMode);
    }

    [Fact]
    public async Task CompleteOnboardingCommand_EnablesSelectedProvider_SavesConfig_AndClearsNeedsOnboarding()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);
        await appState.LoadAsync();

        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, ["deepseek-chat"])]);
        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var configChangedCount = 0;
        appState.ConfigChanged += (_, _) => configChangedCount++;
        var completedRaised = false;
        vm.OnboardingCompleted += (_, _) => completedRaised = true;

        var deepseekPreset = vm.FeaturedPresets.Single(p => p.Id == "deepseek");
        vm.SelectedPreset = deepseekPreset;
        vm.ApiKey = "sk-test-deepseek-123";
        vm.SelectedModel = "deepseek-reasoner";

        await vm.CompleteOnboardingCommand.ExecuteAsync(null);

        Assert.False(appState.NeedsOnboarding);
        Assert.True(completedRaised);
        Assert.Equal(1, configChangedCount);

        var saved = await store.LoadAsync();
        var enabledProvider = Assert.Single(saved.Providers, p => p.IsEnabled);
        Assert.Equal("deepseek", enabledProvider.Id);
        Assert.Equal("sk-test-deepseek-123", enabledProvider.ApiKey);
        Assert.Equal("deepseek-reasoner", enabledProvider.Model);
    }

    [Fact]
    public void FeaturedPresets_ContainsExpectedFiveProviders_AndUpdatesDefaultsOnSelection()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);
        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.Ollama, ["qwen2.5:7b"])]);

        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());

        Assert.Equal(
            ["deepseek", "gemini", "claude", "openai", "ollama"],
            vm.FeaturedPresets.Select(p => p.Id).ToArray());

        var ollama = vm.FeaturedPresets.Single(p => p.Id == "ollama");
        vm.SelectedPreset = ollama;

        Assert.Equal("http://localhost:11434", vm.BaseUrl);
        Assert.Equal("qwen2.5:7b", vm.SelectedModel);
        Assert.False(vm.IsApiKeyRequired);
    }

    [Fact]
    public async Task TestConnectionCommand_ReportsLatencyMsOnSuccess()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);
        await appState.LoadAsync();

        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, ["deepseek-chat", "deepseek-reasoner"])]);
        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());
        vm.SelectedPreset = vm.FeaturedPresets.Single(p => p.Id == "deepseek");
        vm.ApiKey = "sk-valid-key";

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.True(vm.TestSucceeded);
        Assert.NotNull(vm.LastLatencyMs);
        Assert.True(vm.LastLatencyMs >= 0);
        Assert.Contains("ms", vm.TestStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(localization.GetString("Onboarding.TestSuccess"), vm.TestStatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionCommand_ReportsReadableErrorOnFailure()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);
        await appState.LoadAsync();

        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, exceptionToThrow: new HttpRequestException("401 Unauthorized: Invalid API key"))]);
        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());
        vm.SelectedPreset = vm.FeaturedPresets.Single(p => p.Id == "deepseek");
        vm.ApiKey = "sk-invalid";

        await vm.TestConnectionCommand.ExecuteAsync(null);

        Assert.False(vm.TestSucceeded);
        Assert.Contains("401 Unauthorized: Invalid API key", vm.TestStatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SkipCommand_RaisesOnboardingCompleted_WithoutEnablingProvider()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);
        await appState.LoadAsync();

        var gateway = new LlmGateway([new FakeProtocolAdapter(LlmProtocolKind.OpenAICompatible, [])]);
        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var completedRaised = false;
        vm.OnboardingCompleted += (_, _) => completedRaised = true;

        vm.SkipCommand.Execute(null);

        Assert.True(completedRaised);
        Assert.True(appState.NeedsOnboarding);
    }

    [Fact]
    public async Task JsonConfigStore_NormalizesInvalidOrNullThemeMode_ToSystem()
    {
        await File.WriteAllTextAsync(_configPath, """{"ThemeMode":"NeonPink"}""");
        var store = new JsonConfigStore(_configPath);

        var loaded = await store.LoadAsync();
        Assert.Equal("System", loaded.ThemeMode);

        await File.WriteAllTextAsync(_configPath, """{"ThemeMode":"dark"}""");
        var loadedDark = await store.LoadAsync();
        Assert.Equal("Dark", loadedDark.ThemeMode);

        await File.WriteAllTextAsync(_configPath, """{"ThemeMode":null}""");
        var loadedNull = await store.LoadAsync();
        Assert.Equal("System", loadedNull.ThemeMode);
    }

    [Fact]
    public async Task AppStateService_LoadAsyncAndSaveConfigAsync_DispatchPreferencesThroughUiDispatcher()
    {
        await File.WriteAllTextAsync(_configPath, """{"UiLanguage":"en-US","ThemeMode":"Dark"}""");
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var dispatcher = new QueuedUiDispatcher();
        var appState = new AppStateService(store, localization, dispatcher);

        var configChangedCount = 0;
        appState.ConfigChanged += (_, _) => configChangedCount++;

        await appState.LoadAsync();

        // Preferences and ConfigChanged must be marshaled via IUiDispatcher, not invoked off-thread.
        Assert.Equal(1, dispatcher.PendingCount);
        Assert.Equal(LocalizationService.ChineseSimplified, localization.CurrentLanguage);
        Assert.Equal(0, configChangedCount);

        dispatcher.Drain();
        Assert.Equal(LocalizationService.EnglishUnitedStates, localization.CurrentLanguage);
        Assert.Equal(1, configChangedCount);

        appState.Config.UiLanguage = LocalizationService.ChineseSimplified;
        await appState.SaveConfigAsync();

        Assert.Equal(1, dispatcher.PendingCount);
        Assert.Equal(LocalizationService.EnglishUnitedStates, localization.CurrentLanguage);
        Assert.Equal(1, configChangedCount);

        dispatcher.Drain();
        Assert.Equal(LocalizationService.ChineseSimplified, localization.CurrentLanguage);
        Assert.Equal(2, configChangedCount);
    }

    [Fact]
    public async Task TestConnectionCommand_IgnoresStaleResult_WhenSelectedPresetChangesMidFlight()
    {
        var store = new JsonConfigStore(
            _configPath,
            () => new AppConfig { Providers = BuiltInProviderRegistry.CreateDefaultConfigs() });
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization);
        await appState.LoadAsync();

        var gate = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new LlmGateway([new DeferredProtocolAdapter(LlmProtocolKind.OpenAICompatible, gate.Task)]);
        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());

        vm.SelectedPreset = vm.FeaturedPresets.Single(p => p.Id == "deepseek");
        var testTask = vm.TestConnectionCommand.ExecuteAsync(null);

        // Switch preset before the first connection test finishes.
        vm.SelectedPreset = vm.FeaturedPresets.Single(p => p.Id == "ollama");

        gate.SetResult(["deepseek-chat"]);
        await testTask;

        Assert.Null(vm.TestSucceeded);
        Assert.Null(vm.LastLatencyMs);
        Assert.Equal(string.Empty, vm.TestStatusMessage);
        Assert.False(vm.IsTesting);
    }

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public int PendingCount => _queue.Count;

        public void Post(Action action) => _queue.Enqueue(action);

        public void Drain()
        {
            while (_queue.Count > 0)
            {
                _queue.Dequeue()();
            }
        }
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
