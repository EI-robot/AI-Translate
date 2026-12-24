using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public MainWindowViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-mainvm-tests-{Guid.NewGuid():N}");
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
    public async Task TranslateCommand_DispatchesUpdatesThroughUiDispatcher_OrdersCardsBySortOrder_AndDisplaysMetrics()
    {
        var config = CreateTestConfig(
            CreateProvider("claude-p", "claude", "Claude", LlmProtocolKind.ClaudeNative, "claude-sonnet", sortOrder: 2),
            CreateProvider("deepseek-p", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-reasoner", sortOrder: 0),
            CreateProvider("gemini-p", "gemini", "Gemini", LlmProtocolKind.GeminiNative, "gemini-2.5-flash", sortOrder: 1));

        var dispatcher = new QueuedUiDispatcher();
        var adapter = new ScriptedProtocolAdapter(new Dictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>>
        {
            ["deepseek-p"] = _ =>
            [
                new LlmStreamChunk(ReasoningDelta: "Step 1: analyze robotics term."),
                new LlmStreamChunk(ContentDelta: "阻抗控制", Usage: new LlmUsage(12, 26, 38))
            ],
            ["gemini-p"] = _ =>
            [
                new LlmStreamChunk(ContentDelta: "阻抗控制（Gemini）", Usage: new LlmUsage(10, 15, 25))
            ],
            ["claude-p"] = _ =>
            [
                new LlmStreamChunk(ContentDelta: "阻抗控制（Claude）", Usage: new LlmUsage(11, 20, 31))
            ]
        });

        var (vm, _, _) = CreateViewModel(config, adapter, dispatcher);
        vm.SourceText = "Impedance control";

        var translateTask = vm.TranslateCommand.ExecuteAsync(null);
        await translateTask;

        // Nothing should have mutated Cards before draining the UI dispatcher (Review Focus #1).
        Assert.Empty(vm.Cards);
        Assert.True(dispatcher.PendingCount > 0);

        dispatcher.Drain();

        Assert.Equal(3, vm.Cards.Count);
        Assert.Equal(["deepseek-p", "gemini-p", "claude-p"], vm.Cards.Select(c => c.ProviderId).ToArray());
        Assert.Equal(["DeepSeek", "Gemini", "Claude"], vm.Cards.Select(c => c.DisplayName).ToArray());

        var deepseekCard = vm.Cards[0];
        Assert.Equal(ProviderTranslationStatus.Completed, deepseekCard.Status);
        Assert.Equal("Step 1: analyze robotics term.", deepseekCard.ReasoningText);
        Assert.Equal("阻抗控制", deepseekCard.ContentText);
        Assert.NotNull(deepseekCard.Usage);
        Assert.Equal(38, deepseekCard.Usage!.TotalTokens);
        Assert.True(deepseekCard.ElapsedMs >= 0);
        Assert.Contains("38 tok", deepseekCard.MetricsSummary, StringComparison.Ordinal);
        Assert.False(deepseekCard.IsReasoningExpanded);
    }

    [Fact]
    public async Task TranslateCommand_AutoFlipsTargetLanguageViaLanguageDetector()
    {
        var config = CreateTestConfig(
            CreateProvider("deepseek-p", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0));
        config.PrimaryLanguage = LanguageCode.ChineseSimplified;
        config.SecondaryLanguage = LanguageCode.English;

        var capturedSystemPrompts = new List<string>();
        var adapter = new ScriptedProtocolAdapter(new Dictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>>
        {
            ["deepseek-p"] = messages =>
            {
                capturedSystemPrompts.Add(messages[0].Content);
                return [new LlmStreamChunk(ContentDelta: "ok")];
            }
        });

        var (vm, _, _) = CreateViewModel(config, adapter, new InlineUiDispatcher());
        vm.SourceLanguage = LanguageCode.Auto;
        vm.TargetLanguage = LanguageCode.Auto;

        // English input -> flips to zh-CN
        vm.SourceText = "Model predictive control stabilizes the robot.";
        await vm.TranslateCommand.ExecuteAsync(null);

        Assert.Equal(LanguageCode.ChineseSimplified, vm.EffectiveTargetLanguage);
        Assert.Contains("en", vm.DetectedLanguageLabel, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("zh-CN", capturedSystemPrompts[^1], StringComparison.Ordinal);

        // Chinese input -> flips to en
        vm.SourceText = "模型预测控制能够稳定机器人运动。";
        await vm.TranslateCommand.ExecuteAsync(null);

        Assert.Equal(LanguageCode.English, vm.EffectiveTargetLanguage);
        Assert.Contains("zh", vm.DetectedLanguageLabel, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("en", capturedSystemPrompts[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyPureContentCommand_CopiesStrictlyTrimmedContentText_NeverLeaksReasoningOrError()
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
            retryHandler: _ => Task.CompletedTask);

        card.ApplyUpdate(new ProviderTranslationUpdate(
            ProviderId: "deepseek-p",
            ProviderName: "DeepSeek",
            Model: "deepseek-reasoner",
            SortOrder: 0,
            Status: ProviderTranslationStatus.Completed,
            ContentText: "  \n  纯译文内容  \r\n ",
            ReasoningText: "INTERNAL CHAIN OF THOUGHT MUST NEVER BE COPIED",
            ElapsedMs: 1451,
            Usage: new LlmUsage(10, 28, 38),
            ErrorMessage: "Simulated warning text"));

        await card.CopyPureContentCommand.ExecuteAsync(null);

        Assert.Equal("纯译文内容", clipboard.LastCopiedText);
        Assert.DoesNotContain("CHAIN OF THOUGHT", clipboard.LastCopiedText ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Simulated warning", clipboard.LastCopiedText ?? string.Empty, StringComparison.Ordinal);

        // When ContentText is empty/whitespace, even with ReasoningText & ErrorMessage present, do not copy anything.
        clipboard.Reset();
        card.ApplyUpdate(new ProviderTranslationUpdate(
            ProviderId: "deepseek-p",
            ProviderName: "DeepSeek",
            Model: "deepseek-reasoner",
            SortOrder: 0,
            Status: ProviderTranslationStatus.Failed,
            ContentText: "   ",
            ReasoningText: "Reasoning only",
            ErrorMessage: "401 Unauthorized"));

        await card.CopyPureContentCommand.ExecuteAsync(null);

        Assert.Equal(0, clipboard.SetTextCallCount);
        Assert.Null(clipboard.LastCopiedText);
    }

    [Fact]
    public async Task SelectedSceneId_ChangeTriggersReTranslation_OnlyWhenSourceTextIsNonEmpty()
    {
        var config = CreateTestConfig(
            CreateProvider("deepseek-p", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0));

        var systemPrompts = new ConcurrentQueue<string>();
        var adapter = new ScriptedProtocolAdapter(new Dictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>>
        {
            ["deepseek-p"] = messages =>
            {
                systemPrompts.Enqueue(messages[0].Content);
                return [new LlmStreamChunk(ContentDelta: $"translated:{messages[0].Content}")];
            }
        });

        var (vm, _, _) = CreateViewModel(config, adapter, new InlineUiDispatcher());

        // Switching scene with empty source text should NOT trigger translation.
        vm.SelectedSceneId = "academic";
        if (vm.ActiveTranslationTask is not null)
        {
            await vm.ActiveTranslationTask;
        }
        Assert.Empty(systemPrompts);

        // Now enter source text and switch scene -> should automatically re-translate.
        vm.SourceText = "Dexterous manipulation";
        vm.SelectedSceneId = "polish";
        Assert.NotNull(vm.ActiveTranslationTask);
        await vm.ActiveTranslationTask!;

        Assert.Single(systemPrompts);
        Assert.True(systemPrompts.TryDequeue(out var prompt));
        Assert.Contains("polish", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Single(vm.Cards);
        Assert.Contains("polish", vm.Cards[0].ContentText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RetryCardCommand_ReRunsOnlyTargetedProviderCard()
    {
        var config = CreateTestConfig(
            CreateProvider("p1", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0),
            CreateProvider("p2", "openai", "OpenAI", LlmProtocolKind.OpenAICompatible, "gpt-4o-mini", sortOrder: 1));

        var p1Calls = 0;
        var p2Calls = 0;
        var adapter = new ScriptedProtocolAdapter(new Dictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>>
        {
            ["p1"] = _ =>
            {
                var count = Interlocked.Increment(ref p1Calls);
                return [new LlmStreamChunk(ContentDelta: $"P1-run-{count}")];
            },
            ["p2"] = _ =>
            {
                var count = Interlocked.Increment(ref p2Calls);
                return [new LlmStreamChunk(ContentDelta: $"P2-run-{count}")];
            }
        });

        var (vm, _, _) = CreateViewModel(config, adapter, new InlineUiDispatcher());
        vm.SourceText = "Hello robot";
        await vm.TranslateCommand.ExecuteAsync(null);

        Assert.Equal(1, p1Calls);
        Assert.Equal(1, p2Calls);
        Assert.Equal("P1-run-1", vm.Cards[0].ContentText);
        Assert.Equal("P2-run-1", vm.Cards[1].ContentText);

        // Retry only the second card.
        await vm.RetryCardCommand.ExecuteAsync(vm.Cards[1]);

        Assert.Equal(1, p1Calls);
        Assert.Equal(2, p2Calls);
        Assert.Equal("P1-run-1", vm.Cards[0].ContentText);
        Assert.Equal("P2-run-2", vm.Cards[1].ContentText);
    }

    [Fact]
    public async Task SourceActionsAndNavigationEvents_WorkAsExpected()
    {
        var config = CreateTestConfig(
            CreateProvider("p1", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0));
        var adapter = new ScriptedProtocolAdapter(new Dictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>>
        {
            ["p1"] = _ => [new LlmStreamChunk(ContentDelta: "你好")]
        });

        var (vm, clipboard, tts) = CreateViewModel(config, adapter, new InlineUiDispatcher());

        vm.SourceText = "Hello";
        Assert.Equal(5, vm.CharacterCount);

        await vm.CopySourceCommand.ExecuteAsync(null);
        Assert.Equal("Hello", clipboard.LastCopiedText);

        await vm.SpeakSourceCommand.ExecuteAsync(null);
        Assert.Equal("Hello", tts.LastSpokenText);

        vm.SourceLanguage = LanguageCode.English;
        vm.TargetLanguage = LanguageCode.Japanese;
        vm.SwapLanguagesCommand.Execute(null);
        Assert.Equal(LanguageCode.Japanese, vm.SourceLanguage);
        Assert.Equal(LanguageCode.English, vm.TargetLanguage);

        var settingsRequested = false;
        var historyRequested = false;
        vm.OpenSettingsRequested += (_, _) => settingsRequested = true;
        vm.OpenHistoryRequested += (_, _) => historyRequested = true;

        vm.RequestOpenSettingsCommand.Execute(null);
        vm.RequestOpenHistoryCommand.Execute(null);
        Assert.True(settingsRequested);
        Assert.True(historyRequested);

        await vm.TranslateCommand.ExecuteAsync(null);
        Assert.Single(vm.Cards);

        vm.ClearSourceCommand.Execute(null);
        Assert.Equal(string.Empty, vm.SourceText);
        Assert.Equal(0, vm.CharacterCount);
        Assert.Empty(vm.Cards);
    }

    [Fact]
    public async Task TranslateCommand_SupersedesInFlightTranslation_WhenSceneSwitchesMidFlight()
    {
        var config = CreateTestConfig(
            CreateProvider("p1", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0));

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new SupersedingProtocolAdapter(firstStarted, firstCancelled);

        var (vm, _, _) = CreateViewModel(config, adapter, new InlineUiDispatcher());
        vm.SourceText = "Impedance control";

        var firstTask = vm.TranslateCommand.ExecuteAsync(null);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Switching scene while the first translation is still in flight must cancel the first and run the second.
        vm.SelectedSceneId = "academic";
        Assert.NotNull(vm.ActiveTranslationTask);

        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.WhenAll(firstTask, vm.ActiveTranslationTask!);

        Assert.Single(vm.Cards);
        Assert.Equal(ProviderTranslationStatus.Completed, vm.Cards[0].Status);
        Assert.Contains("Academic", vm.Cards[0].ContentText, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.IsTranslating);
    }

    private (MainWindowViewModel ViewModel, FakeClipboardService Clipboard, FakeTtsService Tts) CreateViewModel(
        AppConfig config,
        ILlmProtocolAdapter adapter,
        IUiDispatcher dispatcher)
    {
        var store = new JsonConfigStore(_configPath, () => config);
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var appState = new AppStateService(store, localization, dispatcher, config);
        var gateway = new LlmGateway([adapter]);
        var pipeline = new TranslationPipeline(gateway, () => appState.Config);
        var clipboard = new FakeClipboardService();
        var tts = new FakeTtsService();

        var vm = new MainWindowViewModel(appState, pipeline, clipboard, tts, dispatcher);
        return (vm, clipboard, tts);
    }

    private static AppConfig CreateTestConfig(params ProviderConfig[] providers) => new()
    {
        UiLanguage = LanguageCode.English,
        PrimaryLanguage = LanguageCode.ChineseSimplified,
        SecondaryLanguage = LanguageCode.English,
        Providers = [.. providers],
        Scenes =
        [
            new ScenePrompt
            {
                Id = "translate",
                Name = "翻译",
                IsBuiltIn = true,
                IsDefault = true,
                Messages =
                [
                    new ChatMessageItem("system", "Translate from $source to $target."),
                    new ChatMessageItem("user", "$content")
                ]
            },
            new ScenePrompt
            {
                Id = "academic",
                Name = "学术",
                IsBuiltIn = true,
                IsDefault = false,
                Messages =
                [
                    new ChatMessageItem("system", "Academic translation from $source to $target."),
                    new ChatMessageItem("user", "$content")
                ]
            },
            new ScenePrompt
            {
                Id = "polish",
                Name = "润色",
                IsBuiltIn = true,
                IsDefault = false,
                Messages =
                [
                    new ChatMessageItem("system", "Polish text in $target."),
                    new ChatMessageItem("user", "$content")
                ]
            }
        ]
    };

    private static ProviderConfig CreateProvider(
        string id,
        string presetId,
        string displayName,
        LlmProtocolKind protocol,
        string model,
        int sortOrder) => new()
    {
        Id = id,
        PresetId = presetId,
        DisplayName = displayName,
        Protocol = protocol,
        BaseUrl = "https://example.invalid/v1",
        ApiKey = "sk-test",
        Model = model,
        IsEnabled = true,
        SortOrder = sortOrder
    };

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();

        public int PendingCount => _queue.Count;

        public void Post(Action action) => _queue.Enqueue(action);

        public void Drain()
        {
            while (_queue.TryDequeue(out var action))
            {
                action();
            }
        }
    }

    private sealed class FakeClipboardService : IPlatformClipboardService
    {
        public string? LastCopiedText { get; private set; }
        public int SetTextCallCount { get; private set; }

        public Task<string?> GetTextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(LastCopiedText);

        public Task SetTextAsync(string text, CancellationToken cancellationToken = default)
        {
            LastCopiedText = text;
            SetTextCallCount++;
            return Task.CompletedTask;
        }

        public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<byte[]?>(null);

        public void Reset()
        {
            LastCopiedText = null;
            SetTextCallCount = 0;
        }
    }

    private sealed class FakeTtsService : IPlatformTtsService
    {
        public string? LastSpokenText { get; private set; }
        public string? LastLanguageCode { get; private set; }

        public Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default)
        {
            LastSpokenText = text;
            LastLanguageCode = languageCode;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ScriptedProtocolAdapter : ILlmProtocolAdapter
    {
        private readonly IReadOnlyDictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>> _scripts;

        public ScriptedProtocolAdapter(
            IReadOnlyDictionary<string, Func<IReadOnlyList<ChatMessageItem>, IReadOnlyList<LlmStreamChunk>>> scripts)
        {
            _scripts = scripts;
        }

        public bool CanHandle(LlmProtocolKind protocol) => true;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (!_scripts.TryGetValue(provider.Id, out var factory))
            {
                yield break;
            }

            foreach (var chunk in factory(messages))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return chunk;
            }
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

        public Task<IReadOnlyList<string>> ListModelsAsync(
            ProviderConfig provider,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class SupersedingProtocolAdapter : ILlmProtocolAdapter
    {
        private readonly TaskCompletionSource _firstStarted;
        private readonly TaskCompletionSource _firstCancelled;
        private int _callIndex;

        public SupersedingProtocolAdapter(
            TaskCompletionSource firstStarted,
            TaskCompletionSource firstCancelled)
        {
            _firstStarted = firstStarted;
            _firstCancelled = firstCancelled;
        }

        public bool CanHandle(LlmProtocolKind protocol) => true;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _callIndex);
            if (call == 1)
            {
                _firstStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _firstCancelled.TrySetResult();
                    throw;
                }
            }

            await Task.Yield();
            yield return new LlmStreamChunk(ContentDelta: $"run-{call}:{messages[0].Content}");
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

        public Task<IReadOnlyList<string>> ListModelsAsync(
            ProviderConfig provider,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
}
