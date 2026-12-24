using AITranslate.Core.Config;
using AITranslate.Core.History;
using AITranslate.Core.Models;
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
        var vm = new SettingsWindowViewModel(appState, gateway, localization, new InlineUiDispatcher());

        Assert.NotNull(vm.General);
        Assert.NotNull(vm.Providers);
        Assert.NotNull(vm.Scenes);
        Assert.NotNull(vm.Glossary);
    }
}
