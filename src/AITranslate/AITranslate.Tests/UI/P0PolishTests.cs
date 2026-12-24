using System.Runtime.CompilerServices;
using AITranslate.Core.Config;
using AITranslate.Core.History;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.UI.Controls;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class P0PolishTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public P0PolishTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-p0-polish-tests-{Guid.NewGuid():N}");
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
    public void BobMarkdownParser_ParsesHeadingsInlinesListsAndFencedCodeBlocks()
    {
        const string markdown =
            """
            # Title One
            ## Subtitle Two
            ### Heading Three

            A paragraph with **bold**, *italic*, and `inline_code`.

            - First bullet with **strong**
            * Second bullet with *emphasis*
            1. Ordered item one
            2. Ordered item two

            ```csharp
            var x = 42;
            Console.WriteLine(x);
            ```
            """;

        var blocks = BobMarkdownParser.Parse(markdown);

        Assert.Equal(9, blocks.Count);

        var h1 = Assert.IsType<HeadingBlock>(blocks[0]);
        Assert.Equal(1, h1.Level);
        Assert.Equal([new PlainRun("Title One")], h1.Inlines);

        var h2 = Assert.IsType<HeadingBlock>(blocks[1]);
        Assert.Equal(2, h2.Level);
        Assert.Equal([new PlainRun("Subtitle Two")], h2.Inlines);

        var h3 = Assert.IsType<HeadingBlock>(blocks[2]);
        Assert.Equal(3, h3.Level);
        Assert.Equal([new PlainRun("Heading Three")], h3.Inlines);

        var para = Assert.IsType<ParagraphBlock>(blocks[3]);
        Assert.Equal(
            [
                new PlainRun("A paragraph with "),
                new BoldRun("bold"),
                new PlainRun(", "),
                new ItalicRun("italic"),
                new PlainRun(", and "),
                new InlineCodeRun("inline_code"),
                new PlainRun(".")
            ],
            para.Inlines);

        var ul1 = Assert.IsType<ListItemBlock>(blocks[4]);
        Assert.Equal("•", ul1.Marker);
        Assert.Equal([new PlainRun("First bullet with "), new BoldRun("strong")], ul1.Inlines);

        var ul2 = Assert.IsType<ListItemBlock>(blocks[5]);
        Assert.Equal("•", ul2.Marker);
        Assert.Equal([new PlainRun("Second bullet with "), new ItalicRun("emphasis")], ul2.Inlines);

        var ol1 = Assert.IsType<ListItemBlock>(blocks[6]);
        Assert.Equal("1.", ol1.Marker);
        Assert.Equal([new PlainRun("Ordered item one")], ol1.Inlines);

        var ol2 = Assert.IsType<ListItemBlock>(blocks[7]);
        Assert.Equal("2.", ol2.Marker);
        Assert.Equal([new PlainRun("Ordered item two")], ol2.Inlines);

        var code = Assert.IsType<CodeBlock>(blocks[8]);
        Assert.Equal("csharp", code.Language);
        Assert.True(code.IsClosed);
        Assert.Equal("var x = 42;\nConsole.WriteLine(x);", code.Code);
    }

    [Fact]
    public void BobMarkdownParser_HandlesUnclosedStreamingCodeFenceGracefully()
    {
        const string streamingMarkdown =
            """
            Streaming response:
            ```python
            def greet():
                return "hello"
            """;

        var blocks = BobMarkdownParser.Parse(streamingMarkdown);

        Assert.Equal(2, blocks.Count);
        Assert.IsType<ParagraphBlock>(blocks[0]);

        var code = Assert.IsType<CodeBlock>(blocks[1]);
        Assert.Equal("python", code.Language);
        Assert.False(code.IsClosed);
        Assert.Equal("def greet():\n    return \"hello\"", code.Code);
    }

    [Fact]
    public async Task TranslationCardViewModel_CopyFeedbackAutoResets_AndReasoningElapsedFreezesOnContentStart()
    {
        var clipboard = new FakeClipboardService();
        var tts = new FakeTtsService();
        var card = new TranslationCardViewModel(
            providerId: "deepseek-p",
            presetId: "deepseek",
            displayName: "DeepSeek",
            model: "deepseek-reasoner",
            sortOrder: 0,
            clipboardService: clipboard,
            ttsService: tts,
            retryHandler: _ => Task.CompletedTask,
            copyFeedbackDuration: TimeSpan.FromMilliseconds(120),
            uiDispatcher: new InlineUiDispatcher());

        // Phase 1: Reasoning streaming (no content yet) -> ReasoningElapsedMs tracks elapsed time.
        card.ApplyUpdate(new ProviderTranslationUpdate(
            ProviderId: "deepseek-p",
            ProviderName: "DeepSeek",
            Model: "deepseek-reasoner",
            SortOrder: 0,
            Status: ProviderTranslationStatus.Streaming,
            ContentText: string.Empty,
            ReasoningText: "Step 1...",
            ElapsedMs: 400));

        Assert.Equal(400, card.ReasoningElapsedMs);
        Assert.True(card.HasReasoningDuration);
        Assert.Equal("0.4s", card.ReasoningDurationLabel);

        card.ApplyUpdate(new ProviderTranslationUpdate(
            ProviderId: "deepseek-p",
            ProviderName: "DeepSeek",
            Model: "deepseek-reasoner",
            SortOrder: 0,
            Status: ProviderTranslationStatus.Streaming,
            ContentText: string.Empty,
            ReasoningText: "Step 1... Step 2...",
            ElapsedMs: 820));

        Assert.Equal(820, card.ReasoningElapsedMs);
        Assert.Equal("0.8s", card.ReasoningDurationLabel);

        // Phase 2: Content begins arriving -> ReasoningElapsedMs freezes at 820ms.
        card.ApplyUpdate(new ProviderTranslationUpdate(
            ProviderId: "deepseek-p",
            ProviderName: "DeepSeek",
            Model: "deepseek-reasoner",
            SortOrder: 0,
            Status: ProviderTranslationStatus.Streaming,
            ContentText: "阻抗控制",
            ReasoningText: "Step 1... Step 2...",
            ElapsedMs: 1450));

        Assert.Equal(820, card.ReasoningElapsedMs);
        Assert.Equal("0.8s", card.ReasoningDurationLabel);

        // Phase 3: Completion -> ReasoningElapsedMs remains frozen.
        card.ApplyUpdate(new ProviderTranslationUpdate(
            ProviderId: "deepseek-p",
            ProviderName: "DeepSeek",
            Model: "deepseek-reasoner",
            SortOrder: 0,
            Status: ProviderTranslationStatus.Completed,
            ContentText: "阻抗控制（Impedance Control）",
            ReasoningText: "Step 1... Step 2...",
            ElapsedMs: 2100));

        Assert.Equal(820, card.ReasoningElapsedMs);
        Assert.Equal("0.8s", card.ReasoningDurationLabel);

        // Copy feedback sets JustCopied = true, then auto-resets after copyFeedbackDuration.
        Assert.False(card.JustCopied);
        await card.CopyPureContentCommand.ExecuteAsync(null);
        Assert.True(card.JustCopied);
        Assert.Equal("阻抗控制（Impedance Control）", clipboard.LastCopiedText);

        await Task.Delay(250);
        Assert.False(card.JustCopied);
    }

    [Fact]
    public async Task MainWindowViewModel_DebouncedAutoTranslate_CoalescesRapidEdits_CancelsOnManualTrigger_AndRespectsToggle()
    {
        var callCount = 0;
        var lastSource = string.Empty;
        var completedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var adapter = new CountingProtocolAdapter((messages) =>
        {
            Interlocked.Increment(ref callCount);
            lastSource = messages[^1].Content;
            completedTcs.TrySetResult(true);
            return $"translated:{lastSource}";
        });

        var config = CreateTestConfig(autoTranslate: true, debounceMs: 180);
        var (vm, _) = CreateMainViewModel(config, adapter, LocalizationService.EnglishUnitedStates);

        // 1. Rapid edits coalesce into a single translation.
        vm.SourceText = "H";
        await Task.Delay(40);
        vm.SourceText = "He";
        await Task.Delay(40);
        vm.SourceText = "Hello";

        await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        if (vm.ActiveTranslationTask is not null)
        {
            await vm.ActiveTranslationTask;
        }

        Assert.Equal(1, Volatile.Read(ref callCount));
        Assert.Equal("Hello", lastSource);

        // 2. Manual TranslateCommand immediately cancels pending debounce -> zero double-fire.
        vm.SourceText = "Immediate trigger";
        await vm.TranslateCommand.ExecuteAsync(null);
        Assert.Equal(2, Volatile.Read(ref callCount));

        await Task.Delay(320);
        Assert.Equal(2, Volatile.Read(ref callCount));

        // 3. When AutoTranslate == false, typing does not trigger translation.
        config.AutoTranslate = false;
        vm.SourceText = "Should not auto translate";
        await Task.Delay(320);
        Assert.Equal(2, Volatile.Read(ref callCount));
    }

    [Fact]
    public void MainWindowViewModel_ReportHotkeyConflicts_SetsLocalizedNoticeAndClearsOnDismissOrEmpty()
    {
        var adapter = new CountingProtocolAdapter(_ => "ok");
        var config = CreateTestConfig(autoTranslate: false, debounceMs: 500);
        var (vm, localization) = CreateMainViewModel(config, adapter, LocalizationService.ChineseSimplified);

        Assert.False(vm.HasHotkeyConflictNotice);
        Assert.Null(vm.HotkeyConflictNotice);

        vm.ReportHotkeyConflicts(["Alt+Space", "Alt+D"]);
        Assert.True(vm.HasHotkeyConflictNotice);
        Assert.Contains("Alt+Space, Alt+D", vm.HotkeyConflictNotice, StringComparison.Ordinal);
        Assert.Contains("快捷键", vm.HotkeyConflictNotice, StringComparison.Ordinal);

        // Dismiss clears notice.
        vm.DismissHotkeyConflictNoticeCommand.Execute(null);
        Assert.False(vm.HasHotkeyConflictNotice);
        Assert.Null(vm.HotkeyConflictNotice);

        // Switch to en-US and report again -> English banner.
        localization.SetLanguage(LocalizationService.EnglishUnitedStates);
        vm.ReportHotkeyConflicts(["Alt+Space"]);
        Assert.True(vm.HasHotkeyConflictNotice);
        Assert.Contains("Alt+Space", vm.HotkeyConflictNotice, StringComparison.Ordinal);
        Assert.Contains("global hotkeys", vm.HotkeyConflictNotice, StringComparison.OrdinalIgnoreCase);

        // Empty list clears notice.
        vm.ReportHotkeyConflicts([]);
        Assert.False(vm.HasHotkeyConflictNotice);
        Assert.Null(vm.HotkeyConflictNotice);
    }

    [Fact]
    public async Task HotkeysSettingsViewModel_UsesLocalizedFeedbackInChineseAndEnglish()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var dispatcher = new InlineUiDispatcher();
        var appState = new AppStateService(store, localization, dispatcher);

        using var vm = new HotkeysSettingsViewModel(appState, dispatcher);

        // zh-CN invalid ShowHide
        vm.ShowHideGesture = "InvalidKey";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(localization.GetString("Hotkeys.Error.ShowHide"), vm.ValidationMessage);

        // zh-CN duplicate
        vm.ShowHideGesture = "Alt+D";
        vm.SelectionTranslateGesture = "Alt+D";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(localization.GetString("Hotkeys.Error.Duplicate"), vm.ValidationMessage);

        // zh-CN saved
        vm.ShowHideGesture = "Alt+Space";
        vm.SelectionTranslateGesture = "Alt+D";
        vm.ScreenshotTranslateGesture = "Alt+S";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(localization.GetString("Hotkeys.Saved"), vm.StatusMessage);

        // Switch to en-US
        localization.SetLanguage(LocalizationService.EnglishUnitedStates);

        vm.ScreenshotTranslateGesture = "Bad";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(localization.GetString("Hotkeys.Error.Screenshot"), vm.ValidationMessage);

        vm.ScreenshotTranslateGesture = "Ctrl+Shift+S";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(localization.GetString("Hotkeys.Saved"), vm.StatusMessage);
    }

    [Fact]
    public void GeneralSettingsViewModel_AndHistoryViewModel_LocalizeOptionsAndRecordCount()
    {
        var store = new JsonConfigStore(_configPath, AppStateService.CreateDefaultAppConfig);
        var localization = new LocalizationService(LocalizationService.ChineseSimplified);
        var dispatcher = new InlineUiDispatcher();
        var appState = new AppStateService(store, localization, dispatcher);

        using var generalVm = new GeneralSettingsViewModel(appState, localization, dispatcher);
        Assert.Equal("跟随系统", generalVm.ThemeModeOptions[0].Label);
        Assert.Equal("系统离线语音", generalVm.TtsModeOptions[0].Label);
        Assert.Equal("云端 LLM 语音", generalVm.TtsModeOptions[1].Label);

        localization.SetLanguage(LocalizationService.EnglishUnitedStates);
        Assert.Equal("Follow System", generalVm.ThemeModeOptions[0].Label);
        Assert.Equal("System Offline TTS", generalVm.TtsModeOptions[0].Label);
        Assert.Equal("LLM API TTS", generalVm.TtsModeOptions[1].Label);

        var historyVm = new HistoryViewModel(new EmptyHistoryStore(), dispatcher, localization: localization);
        Assert.Equal("0 records", historyVm.RecordCountText);

        localization.SetLanguage(LocalizationService.ChineseSimplified);
        Assert.Equal("共 0 条记录", historyVm.RecordCountText);
    }

    private (MainWindowViewModel ViewModel, LocalizationService Localization) CreateMainViewModel(
        AppConfig config,
        ILlmProtocolAdapter adapter,
        string language)
    {
        var store = new JsonConfigStore(_configPath, () => config);
        var localization = new LocalizationService(language);
        var dispatcher = new InlineUiDispatcher();
        var appState = new AppStateService(store, localization, dispatcher, config);
        var gateway = new LlmGateway([adapter]);
        var pipeline = new TranslationPipeline(gateway, () => appState.Config);
        var vm = new MainWindowViewModel(
            appState,
            pipeline,
            new FakeClipboardService(),
            new FakeTtsService(),
            dispatcher);
        return (vm, localization);
    }

    private static AppConfig CreateTestConfig(bool autoTranslate, int debounceMs) => new()
    {
        UiLanguage = LanguageCode.English,
        PrimaryLanguage = LanguageCode.ChineseSimplified,
        SecondaryLanguage = LanguageCode.English,
        AutoTranslate = autoTranslate,
        AutoTranslateDebounceMs = debounceMs,
        Providers =
        [
            new ProviderConfig
            {
                Id = "openai",
                PresetId = "openai",
                DisplayName = "OpenAI",
                Protocol = LlmProtocolKind.OpenAICompatible,
                BaseUrl = "https://example.invalid/v1",
                ApiKey = "sk-test",
                Model = "gpt-4o-mini",
                IsEnabled = true,
                SortOrder = 0
            }
        ],
        Scenes = AppStateService.CreateDefaultScenes()
    };

    private sealed class FakeClipboardService : IPlatformClipboardService
    {
        public string? LastCopiedText { get; private set; }

        public Task<string?> GetTextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(LastCopiedText);

        public Task SetTextAsync(string text, CancellationToken cancellationToken = default)
        {
            LastCopiedText = text;
            return Task.CompletedTask;
        }

        public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);
    }

    private sealed class FakeTtsService : IPlatformTtsService
    {
        public Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class CountingProtocolAdapter(Func<IReadOnlyList<ChatMessageItem>, string> responder) : ILlmProtocolAdapter
    {
        public bool CanHandle(LlmProtocolKind protocol) => true;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new LlmStreamChunk(ContentDelta: responder(messages));
        }

        public async IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
            ProviderConfig provider,
            byte[] imageBytes,
            string mimeType,
            IReadOnlyList<ChatMessageItem> messages,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(ProviderConfig provider, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class EmptyHistoryStore : IHistoryStore
    {
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<long> AddAsync(HistoryRecord record, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<IReadOnlyList<HistoryRecord>> SearchAsync(string? keyword = null, int limit = 50, int offset = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistoryRecord>>([]);
        public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
