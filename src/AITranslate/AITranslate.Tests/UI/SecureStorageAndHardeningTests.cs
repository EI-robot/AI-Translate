using System.Collections.Concurrent;
using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.Desktop.Platforms;
using AITranslate.Desktop.Platforms.Linux;
using AITranslate.Desktop.Platforms.Windows;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Registry;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class SecureStorageAndHardeningTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public SecureStorageAndHardeningTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-secure-hardening-{Guid.NewGuid():N}");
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
            // Best-effort cleanup.
        }
    }

    [Fact]
    public async Task AppStateService_SaveConfigAsync_ScrubsApiKeyOnDisk_AndRehydratesFromSecureStorage()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var secureStorage = new InMemorySecureStorage();

        var appState = new AppStateService(store, localization, new InlineUiDispatcher(), secureStorage: secureStorage);
        await appState.LoadAsync();

        var openai = appState.Config.Providers.Single(p => p.Id == "openai");
        openai.ApiKey = "sk-secret-openai-key-12345";
        openai.IsEnabled = true;

        await appState.SaveConfigAsync();

        // Disk file must NOT contain plaintext secret.
        var rawJson = await File.ReadAllTextAsync(_configPath);
        Assert.DoesNotContain("sk-secret-openai-key-12345", rawJson, StringComparison.Ordinal);

        var diskConfig = await store.LoadAsync();
        Assert.Equal(string.Empty, diskConfig.Providers.Single(p => p.Id == "openai").ApiKey);

        // Secure storage must hold the key under provider:{id}:apikey.
        Assert.Equal("sk-secret-openai-key-12345", await secureStorage.GetAsync("provider:openai:apikey"));

        // Re-loading in a fresh AppStateService rehydrates the key in memory.
        var reloadedState = new AppStateService(store, localization, new InlineUiDispatcher(), secureStorage: secureStorage);
        await reloadedState.LoadAsync();
        Assert.Equal("sk-secret-openai-key-12345", reloadedState.Config.Providers.Single(p => p.Id == "openai").ApiKey);

        // Clearing the API key removes it from secure storage.
        reloadedState.Config.Providers.Single(p => p.Id == "openai").ApiKey = string.Empty;
        await reloadedState.SaveConfigAsync();
        Assert.Null(await secureStorage.GetAsync("provider:openai:apikey"));
    }

    [Fact]
    public async Task AppStateService_LoadAsync_MigratesLegacyPlaintextApiKey_AndScrubsConfigJson()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var legacyConfig = AppStateService.CreateDefaultAppConfig();
        var deepseek = legacyConfig.Providers.Single(p => p.Id == "deepseek");
        deepseek.ApiKey = "sk-legacy-plaintext-999";
        deepseek.IsEnabled = true;
        await store.SaveAsync(legacyConfig);

        // Precondition: plaintext key exists in config.json.
        Assert.Contains("sk-legacy-plaintext-999", await File.ReadAllTextAsync(_configPath), StringComparison.Ordinal);

        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var secureStorage = new InMemorySecureStorage();
        var appState = new AppStateService(store, localization, new InlineUiDispatcher(), secureStorage: secureStorage);

        await appState.LoadAsync();

        // Key is migrated to secure storage and remains available in memory.
        Assert.Equal("sk-legacy-plaintext-999", appState.Config.Providers.Single(p => p.Id == "deepseek").ApiKey);
        Assert.Equal("sk-legacy-plaintext-999", await secureStorage.GetAsync("provider:deepseek:apikey"));

        // config.json on disk is immediately scrubbed.
        var scrubbedJson = await File.ReadAllTextAsync(_configPath);
        Assert.DoesNotContain("sk-legacy-plaintext-999", scrubbedJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppStateService_ConcurrentSaveAndProviderMutation_DoesNotThrow()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var secureStorage = new InMemorySecureStorage();
        var appState = new AppStateService(store, localization, new InlineUiDispatcher(), secureStorage: secureStorage);
        await appState.LoadAsync();

        using var cts = new CancellationTokenSource();

        var mutatorTask = Task.Run(() =>
        {
            for (var i = 0; i < 60 && !cts.IsCancellationRequested; i++)
            {
                var custom = BuiltInProviderRegistry.CreateCustomConfig(
                    displayName: $"Race Provider {i}",
                    baseUrl: "https://example.com/v1",
                    model: "gpt-4o-mini",
                    apiKey: $"sk-race-{i}");
                appState.Config.Providers.Add(custom);
                Thread.Yield();
                appState.Config.Providers.Remove(custom);
            }
        });

        var saverTask = Task.Run(async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                await appState.SaveConfigAsync();
            }
        });

        await Task.WhenAll(mutatorTask, saverTask);
        cts.Cancel();
    }

    [Fact]
    public async Task GeneralSettingsViewModel_DisposeDuringInFlightSave_DoesNotThrowObjectDisposedException()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var appState = new AppStateService(store, localization, new InlineUiDispatcher());
        await appState.LoadAsync();

        var vm = new GeneralSettingsViewModel(appState, localization, new InlineUiDispatcher());
        vm.ThemeMode = "Dark";

        var saveTask = vm.SaveCommand.ExecuteAsync(null);
        vm.Dispose();

        // Must complete cleanly without ObjectDisposedException.
        await saveTask;

        // Disposing again is idempotent.
        vm.Dispose();
    }

    [Fact]
    public async Task OnboardingViewModel_SwitchingPresetMidFlight_CancelsPreviousTestAndAllowsImmediateRetest()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var appState = new AppStateService(store, localization, new InlineUiDispatcher());
        await appState.LoadAsync();

        var slowCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new PerPresetDelayAdapter(
            slowProviderId: "deepseek",
            onSlowCancelled: () => slowCancelled.TrySetResult(true));
        var gateway = new LlmGateway([adapter]);

        var vm = new OnboardingViewModel(appState, gateway, localization, new InlineUiDispatcher());
        var deepseek = vm.FeaturedPresets.Single(p => p.Id == "deepseek");
        var openai = vm.FeaturedPresets.Single(p => p.Id == "openai");

        vm.SelectedPreset = deepseek;
        var slowTask = vm.TestConnectionCommand.ExecuteAsync(null);

        // Switch preset while first test is still in flight.
        vm.SelectedPreset = openai;
        Assert.True(vm.TestConnectionCommand.CanExecute(null));

        await vm.TestConnectionCommand.ExecuteAsync(null);
        await slowTask;

        Assert.True(await slowCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(vm.TestSucceeded);
        Assert.Contains("openai-fast", vm.RecommendedModels);
    }

    [Fact]
    public async Task ScenesAndGlossaryViewModels_WithAsyncDeferredDispatcher_PersistMutationsAccurately()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var appState = new AppStateService(store, localization, new InlineUiDispatcher());
        await appState.LoadAsync();

        var deferredDispatcher = new DeferredUiDispatcher();

        // Scenes: add, set default, delete with deferred UI dispatcher.
        var scenesVm = new ScenesSettingsViewModel(appState, deferredDispatcher);
        var initialSceneCount = scenesVm.Scenes.Count;

        await scenesVm.AddSceneCommand.ExecuteAsync(null);
        // Even BEFORE draining deferredDispatcher, config.json must already contain the new scene.
        var afterAddConfig = await store.LoadAsync();
        Assert.Equal(initialSceneCount + 1, afterAddConfig.Scenes.Count);
        deferredDispatcher.Drain();

        var addedScene = scenesVm.Scenes.Last();
        await scenesVm.SetDefaultSceneCommand.ExecuteAsync(addedScene);
        var afterDefaultConfig = await store.LoadAsync();
        Assert.True(afterDefaultConfig.Scenes.Single(s => s.Id == addedScene.Id).IsDefault);
        deferredDispatcher.Drain();

        await scenesVm.DeleteSceneCommand.ExecuteAsync(addedScene);
        var afterDeleteConfig = await store.LoadAsync();
        Assert.Equal(initialSceneCount, afterDeleteConfig.Scenes.Count);
        Assert.DoesNotContain(afterDeleteConfig.Scenes, s => s.Id == addedScene.Id);
        deferredDispatcher.Drain();

        // Glossary: add and delete with deferred UI dispatcher.
        var glossaryVm = new GlossarySettingsViewModel(appState, deferredDispatcher);
        glossaryVm.NewSourceTerm = "Impedance Control";
        glossaryVm.NewTargetTerm = "阻抗控制";
        glossaryVm.NewNote = "Control theory";

        await glossaryVm.AddEntryCommand.ExecuteAsync(null);
        var afterGlossaryAdd = await store.LoadAsync();
        var savedEntry = Assert.Single(afterGlossaryAdd.Glossary);
        Assert.Equal("Impedance Control", savedEntry.SourceTerm);
        Assert.Equal("阻抗控制", savedEntry.TargetTerm);
        deferredDispatcher.Drain();

        await glossaryVm.DeleteEntryCommand.ExecuteAsync(glossaryVm.Entries[0]);
        var afterGlossaryDelete = await store.LoadAsync();
        Assert.Empty(afterGlossaryDelete.Glossary);
        deferredDispatcher.Drain();
    }

    [Fact]
    public async Task WindowsSecureStorage_RoundTripsDpapiEncryption_OnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var storage = PlatformServiceFactory.CreateSecureStorage(_tempDir);
        Assert.IsType<WindowsSecureStorage>(storage);

        const string key = "provider:openai:apikey";
        const string secret = "sk-windows-dpapi-test-secret-789";

        await storage.SetAsync(key, secret);

        // Verify stored file on disk is encrypted (no plaintext).
        var secretFiles = Directory.GetFiles(Path.Combine(_tempDir, "secrets"), "*.dpapi");
        var secretFile = Assert.Single(secretFiles);
        var rawText = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(secretFile));
        Assert.DoesNotContain(secret, rawText, StringComparison.Ordinal);

        Assert.Equal(secret, await storage.GetAsync(key));

        await storage.RemoveAsync(key);
        Assert.Null(await storage.GetAsync(key));
    }

    [Fact]
    public async Task LinuxSecureStorage_FallbackAesGcmVault_RoundTripsAndRemoves()
    {
        var vaultDir = Path.Combine(_tempDir, "linux-vault");
        var storage = new LinuxSecureStorage(vaultDir);

        const string key = "provider:claude:apikey";
        const string secret = "sk-ant-linux-fallback-456";

        await storage.SetAsync(key, secret);
        Assert.Equal(secret, await storage.GetAsync(key));

        // When running on non-Linux (no secret-tool), verify encrypted .aesgcm file exists and contains no plaintext.
        if (!OperatingSystem.IsLinux())
        {
            var secretFiles = Directory.GetFiles(Path.Combine(vaultDir, "secrets"), "*.aesgcm");
            var secretFile = Assert.Single(secretFiles);
            var rawText = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(secretFile));
            Assert.DoesNotContain(secret, rawText, StringComparison.Ordinal);
        }

        await storage.RemoveAsync(key);
        Assert.Null(await storage.GetAsync(key));
    }

    private sealed class InMemorySecureStorage : IPlatformSecureStorage
    {
        private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            _values.TryGetValue(key, out var value);
            return Task.FromResult<string?>(value);
        }

        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _values.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class DeferredUiDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();

        public void Post(Action action) => _queue.Enqueue(action);

        public void Drain()
        {
            while (_queue.TryDequeue(out var action))
            {
                action();
            }
        }
    }

    private sealed class PerPresetDelayAdapter(string slowProviderId, Action onSlowCancelled) : ILlmProtocolAdapter
    {
        public bool CanHandle(LlmProtocolKind protocol) => protocol == LlmProtocolKind.OpenAICompatible;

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

        public async Task<IReadOnlyList<string>> ListModelsAsync(ProviderConfig provider, CancellationToken cancellationToken = default)
        {
            if (string.Equals(provider.Id, slowProviderId, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    onSlowCancelled();
                    throw;
                }
            }

            return ["openai-fast"];
        }
    }
}
