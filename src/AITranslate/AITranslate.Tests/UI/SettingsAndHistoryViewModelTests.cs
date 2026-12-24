using System.Text.Json;
using AITranslate.Core.Config;
using AITranslate.Core.History;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Registry;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class SettingsAndHistoryViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;
    private readonly string _historyDbPath;

    public SettingsAndHistoryViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-settings-history-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "config.json");
        _historyDbPath = Path.Combine(_tempDir, "history.db");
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

    private async Task<(AppStateService AppState, JsonConfigStore Store, LocalizationService Localization)> CreateAppStateAsync()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var appState = new AppStateService(store, localization, new InlineUiDispatcher());
        await appState.LoadAsync();
        return (appState, store, localization);
    }

    [Fact]
    public async Task GeneralSettingsViewModel_UpdatesLanguageThemeAutoFlipAndTtsMode_AndPersists()
    {
        var (appState, store, localization) = await CreateAppStateAsync();
        var vm = new GeneralSettingsViewModel(appState, localization, new InlineUiDispatcher());

        Assert.Equal(LocalizationService.ChineseSimplified, vm.UiLanguage);
        Assert.Equal("System", vm.ThemeMode);
        Assert.Equal(LanguageCode.ChineseSimplified, vm.PrimaryLanguage);
        Assert.Equal(LanguageCode.English, vm.SecondaryLanguage);
        Assert.Equal(TtsMode.SystemOffline, vm.TtsMode);
        Assert.False(vm.IsLlmTtsMode);

        vm.UiLanguage = LocalizationService.EnglishUnitedStates;
        vm.ThemeMode = "Dark";
        vm.PrimaryLanguage = LanguageCode.Japanese;
        vm.SecondaryLanguage = LanguageCode.English;
        vm.TtsMode = TtsMode.LlmApi;
        vm.TtsProviderId = "openai";

        // Immediate runtime effect on localization service.
        Assert.Equal(LocalizationService.EnglishUnitedStates, localization.CurrentLanguage);
        Assert.True(vm.IsLlmTtsMode);

        await vm.SaveCommand.ExecuteAsync(null);

        var persisted = await store.LoadAsync();
        Assert.Equal(LocalizationService.EnglishUnitedStates, persisted.UiLanguage);
        Assert.Equal("Dark", persisted.ThemeMode);
        Assert.Equal(LanguageCode.Japanese, persisted.PrimaryLanguage);
        Assert.Equal(LanguageCode.English, persisted.SecondaryLanguage);
        Assert.Equal(TtsMode.LlmApi, persisted.TtsMode);
        Assert.Equal("openai", persisted.TtsProviderId);
    }

    [Fact]
    public async Task ScenesSettingsViewModel_AddsEditsSetsDefaultProtectsBuiltInAndDeletesCustomScene()
    {
        var (appState, store, _) = await CreateAppStateAsync();
        var vm = new ScenesSettingsViewModel(appState, new InlineUiDispatcher());

        var initialCount = vm.Scenes.Count;
        Assert.True(initialCount >= 4);

        // Built-in scene cannot be deleted.
        var builtIn = vm.Scenes.First(s => s.IsBuiltIn);
        await vm.DeleteSceneCommand.ExecuteAsync(builtIn);
        Assert.Equal(initialCount, vm.Scenes.Count);

        // Add custom scene -> selected and persisted.
        await vm.AddSceneCommand.ExecuteAsync(null);
        Assert.Equal(initialCount + 1, vm.Scenes.Count);
        Assert.NotNull(vm.SelectedScene);
        Assert.False(vm.SelectedScene!.IsBuiltIn);

        var customScene = vm.SelectedScene;
        customScene.Name = "Code Review";
        customScene.Description = "Translate code comments cleanly";
        customScene.SystemPrompt = "Translate comments from $source to $target accurately.";
        await vm.SaveSceneCommand.ExecuteAsync(null);

        await vm.SetDefaultSceneCommand.ExecuteAsync(customScene);
        Assert.True(customScene.IsDefault);
        Assert.Single(vm.Scenes, s => s.IsDefault);

        var persistedAfterAdd = await store.LoadAsync();
        var savedCustom = persistedAfterAdd.Scenes.Single(s => s.Id == customScene.Id);
        Assert.Equal("Code Review", savedCustom.Name);
        Assert.True(savedCustom.IsDefault);
        Assert.Contains(savedCustom.Messages, m => m.Role == "system" && m.Content.Contains("Translate comments", StringComparison.Ordinal));

        // Delete custom scene -> removed and default falls back cleanly.
        await vm.DeleteSceneCommand.ExecuteAsync(customScene);
        Assert.Equal(initialCount, vm.Scenes.Count);
        Assert.DoesNotContain(vm.Scenes, s => s.Id == customScene.Id);
        Assert.Single(vm.Scenes, s => s.IsDefault);

        var persistedAfterDelete = await store.LoadAsync();
        Assert.DoesNotContain(persistedAfterDelete.Scenes, s => s.Id == customScene.Id);
    }

    [Fact]
    public async Task GlossarySettingsViewModel_AddsDeletesAndPersistsTerms()
    {
        var (appState, store, _) = await CreateAppStateAsync();
        var vm = new GlossarySettingsViewModel(appState, new InlineUiDispatcher());

        Assert.Empty(vm.Entries);
        Assert.False(vm.HasEntries);

        // Blank entries are ignored.
        vm.NewSourceTerm = "   ";
        vm.NewTargetTerm = "Ignored";
        await vm.AddEntryCommand.ExecuteAsync(null);
        Assert.Empty(vm.Entries);

        // Valid entry is added, inputs cleared, and persisted.
        vm.NewSourceTerm = "Dexterous Hand";
        vm.NewTargetTerm = "灵巧手";
        vm.NewNote = "Robotics domain";
        await vm.AddEntryCommand.ExecuteAsync(null);

        Assert.Single(vm.Entries);
        Assert.True(vm.HasEntries);
        Assert.Equal(string.Empty, vm.NewSourceTerm);
        Assert.Equal(string.Empty, vm.NewTargetTerm);
        Assert.Equal(string.Empty, vm.NewNote);

        var persistedAfterAdd = await store.LoadAsync();
        var saved = Assert.Single(persistedAfterAdd.Glossary);
        Assert.Equal("Dexterous Hand", saved.SourceTerm);
        Assert.Equal("灵巧手", saved.TargetTerm);
        Assert.Equal("Robotics domain", saved.Note);

        // Delete entry -> removed and persisted.
        await vm.DeleteEntryCommand.ExecuteAsync(vm.Entries[0]);
        Assert.Empty(vm.Entries);
        Assert.False(vm.HasEntries);

        var persistedAfterDelete = await store.LoadAsync();
        Assert.Empty(persistedAfterDelete.Glossary);
    }

    [Fact]
    public async Task HistoryViewModel_LoadsFiltersRestoresDeletesAndClearsRecords()
    {
        var historyStore = new SqliteHistoryStore(_historyDbPath);
        await historyStore.InitializeAsync();

        var firstId = await historyStore.AddAsync(new HistoryRecord
        {
            SourceText = "Hello world",
            SourceLang = LanguageCode.English,
            TargetLang = LanguageCode.ChineseSimplified,
            SceneId = "translate",
            ResultsJson = """[{"ProviderName":"OpenAI","Text":"你好世界"}]""",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero)
        });

        var secondId = await historyStore.AddAsync(new HistoryRecord
        {
            SourceText = "Impedance control for dexterous hand",
            SourceLang = LanguageCode.English,
            TargetLang = LanguageCode.ChineseSimplified,
            SceneId = "academic",
            ResultsJson = """[{"ProviderName":"DeepSeek","Text":"灵巧手阻抗控制"}]""",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.Zero)
        });

        HistoryRecord? restoredViaCallback = null;
        HistoryRecord? restoredViaEvent = null;

        var vm = new HistoryViewModel(
            historyStore,
            new InlineUiDispatcher(),
            record => restoredViaCallback = record);
        vm.RecordRestoreRequested += (_, record) => restoredViaEvent = record;

        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Records.Count);
        Assert.Equal(secondId, vm.Records[0].Id);
        Assert.Equal(firstId, vm.Records[1].Id);
        Assert.True(vm.HasRecords);

        // Filter by keyword.
        vm.SearchKeyword = "Impedance";
        await vm.SearchCommand.ExecuteAsync(null);
        var matched = Assert.Single(vm.Records);
        Assert.Equal(secondId, matched.Id);

        // Restore selected record.
        vm.RestoreRecordCommand.Execute(matched);
        Assert.NotNull(restoredViaCallback);
        Assert.Equal(secondId, restoredViaCallback!.Id);
        Assert.Equal("Impedance control for dexterous hand", restoredViaCallback.SourceText);
        Assert.NotNull(restoredViaEvent);
        Assert.Equal(secondId, restoredViaEvent!.Id);

        // Delete single record.
        await vm.DeleteRecordCommand.ExecuteAsync(matched);
        Assert.Empty(vm.Records);

        // Reset filter -> first record still exists.
        vm.SearchKeyword = string.Empty;
        await vm.SearchCommand.ExecuteAsync(null);
        var remaining = Assert.Single(vm.Records);
        Assert.Equal(firstId, remaining.Id);

        // Clear all.
        await vm.ClearAllCommand.ExecuteAsync(null);
        Assert.Empty(vm.Records);
        Assert.False(vm.HasRecords);

        var dbRemaining = await historyStore.SearchAsync();
        Assert.Empty(dbRemaining);
    }

    [Fact]
    public async Task SettingsWindowViewModel_ExposesAllChildViewModels()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([]);
        using var vm = new SettingsWindowViewModel(appState, gateway, localization, new InlineUiDispatcher());

        Assert.NotNull(vm.General);
        Assert.NotNull(vm.Providers);
        Assert.NotNull(vm.Scenes);
        Assert.NotNull(vm.Glossary);
    }

    [Fact]
    public void HistoryItemViewModel_ExtractsContentTextFromSerializedProviderTranslationUpdates()
    {
        var updates = new[]
        {
            new ProviderTranslationUpdate(
                ProviderId: "openai",
                ProviderName: "OpenAI",
                Model: "gpt-4o-mini",
                SortOrder: 0,
                Status: ProviderTranslationStatus.Completed,
                ContentText: "灵巧手阻抗控制",
                ReasoningText: "internal thoughts")
        };

        var record = new HistoryRecord
        {
            Id = 42,
            SourceText = "Dexterous hand impedance control",
            SourceLang = LanguageCode.English,
            TargetLang = LanguageCode.ChineseSimplified,
            SceneId = "translate",
            ResultsJson = JsonSerializer.Serialize(updates)
        };

        var item = new HistoryItemViewModel(record);

        Assert.Equal("灵巧手阻抗控制", item.PreviewResult);
    }

    [Fact]
    public async Task MainWindowViewModel_RestoreFromHistory_TriggersTranslationForSameSceneRecord()
    {
        var (appState, _, _) = await CreateAppStateAsync();
        var provider = appState.Config.Providers.First(p => p.Id == "openai");
        provider.IsEnabled = true;

        var adapter = new StubStreamingProtocolAdapter(LlmProtocolKind.OpenAICompatible, "已恢复译文");
        var gateway = new LlmGateway([adapter]);
        var pipeline = new TranslationPipeline(gateway, () => appState.Config);
        var mainVm = new MainWindowViewModel(
            appState,
            pipeline,
            new StubClipboard(),
            new StubTts(),
            new InlineUiDispatcher());

        Assert.Equal("translate", mainVm.SelectedSceneId);

        var record = new HistoryRecord
        {
            Id = 7,
            SourceText = "Restore me",
            SourceLang = LanguageCode.English,
            TargetLang = LanguageCode.ChineseSimplified,
            SceneId = "translate"
        };

        mainVm.RestoreFromHistory(record);

        Assert.NotNull(mainVm.ActiveTranslationTask);
        await mainVm.ActiveTranslationTask!;

        Assert.Equal("Restore me", mainVm.SourceText);
        Assert.Equal(LanguageCode.English, mainVm.SourceLanguage);
        Assert.Equal(LanguageCode.ChineseSimplified, mainVm.TargetLanguage);
        var card = Assert.Single(mainVm.Cards);
        Assert.Equal("已恢复译文", card.ContentText);
    }

    [Fact]
    public async Task SettingsWindowViewModel_Dispose_UnsubscribesGeneralFromConfigChanged()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var gateway = new LlmGateway([]);
        var vm = new SettingsWindowViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var initialCount = vm.General.TtsProviderOptions.Count;
        vm.Dispose();

        // Mutate config and save after dispose: General must not receive updates or throw.
        appState.Config.Providers.Add(BuiltInProviderRegistry.CreateCustomConfig(
            displayName: "After Dispose Provider",
            baseUrl: "https://example.com/v1",
            model: "test-model"));
        await appState.SaveConfigAsync();

        Assert.Equal(initialCount, vm.General.TtsProviderOptions.Count);
    }

    [Fact]
    public async Task ProvidersSettingsViewModel_SwitchingProviderMidFlight_UnblocksNewProviderAndCancelsSlowRequest()
    {
        var (appState, _, localization) = await CreateAppStateAsync();
        var providerACancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new PerProviderDelayAdapter(
            slowProviderId: "deepseek",
            onSlowCancelled: () => providerACancelled.TrySetResult(true));
        var gateway = new LlmGateway([adapter]);
        using var vm = new ProvidersSettingsViewModel(appState, gateway, localization, new InlineUiDispatcher());

        var deepseek = vm.Providers.Single(p => p.Id == "deepseek");
        var openai = vm.Providers.Single(p => p.Id == "openai");

        vm.SelectedProvider = deepseek;
        var slowTask = vm.TestConnectionCommand.ExecuteAsync(null);

        // Switch immediately to Provider B while Provider A is in flight.
        vm.SelectedProvider = openai;
        Assert.True(vm.TestConnectionCommand.CanExecute(null));
        Assert.True(vm.RefreshModelsCommand.CanExecute(null));

        await vm.TestConnectionCommand.ExecuteAsync(null);
        await slowTask;

        Assert.True(await providerACancelled.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(vm.TestSucceeded);
        Assert.Contains("openai-fast", openai.AvailableModels);
    }

    private sealed class StubClipboard : IPlatformClipboardService
    {
        public Task<string?> GetTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
    }

    private sealed class StubTts : IPlatformTtsService
    {
        public Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubStreamingProtocolAdapter(LlmProtocolKind protocol, string reply) : ILlmProtocolAdapter
    {
        public bool CanHandle(LlmProtocolKind kind) => kind == protocol;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new LlmStreamChunk(ContentDelta: reply);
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

        public Task<IReadOnlyList<string>> ListModelsAsync(ProviderConfig provider, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["gpt-4o-mini"]);
    }

    private sealed class PerProviderDelayAdapter(string slowProviderId, Action onSlowCancelled) : ILlmProtocolAdapter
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
