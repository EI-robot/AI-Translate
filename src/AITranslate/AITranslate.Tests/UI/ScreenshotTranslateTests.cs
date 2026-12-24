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

public sealed class ScreenshotTranslateTests : IDisposable
{
    private static readonly byte[] SamplePngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52
    ];

    private readonly string _tempDir;
    private readonly string _configPath;

    public ScreenshotTranslateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-screenshot-tests-{Guid.NewGuid():N}");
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
    public async Task TranslateScreenshotAsync_WithConfiguredPrimaryVlm_StreamsSingleVlmCardAndUpdatesMetrics()
    {
        var config = CreateTestConfig(
            primaryVlmProviderId: "gemini-vlm",
            CreateProvider("deepseek-text", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0, isEnabled: true, supportsVision: false),
            CreateProvider("gemini-vlm", "gemini", "Gemini Vision", LlmProtocolKind.GeminiNative, "gemini-2.5-flash", sortOrder: 1, isEnabled: true, supportsVision: true));

        var dispatcher = new QueuedUiDispatcher();
        var adapter = new RecordingVisionAdapter(
        [
            new LlmStreamChunk(ReasoningDelta: "Reading OCR text from screenshot..."),
            new LlmStreamChunk(ContentDelta: "视觉语言模型"),
            new LlmStreamChunk(ContentDelta: "截图翻译", Usage: new LlmUsage(120, 16, 136))
        ]);

        var vm = CreateViewModel(config, adapter, dispatcher, LocalizationService.EnglishUnitedStates);

        await vm.TranslateScreenshotAsync(SamplePngBytes);

        // Updates must be marshaled through IUiDispatcher.Post.
        Assert.Empty(vm.Cards);
        Assert.True(dispatcher.PendingCount > 0);

        dispatcher.Drain();

        Assert.Equal(0, adapter.ChatCallCount);
        Assert.Equal(1, adapter.VisionCallCount);
        Assert.Equal("gemini-vlm", adapter.LastProviderId);
        Assert.Equal("image/png", adapter.LastMimeType);
        Assert.Equal(SamplePngBytes, adapter.LastImageBytes);

        Assert.False(vm.HasScreenshotNotice);
        Assert.False(vm.IsTranslating);

        var card = Assert.Single(vm.Cards);
        Assert.Equal("gemini-vlm", card.ProviderId);
        Assert.Equal("Gemini Vision", card.DisplayName);
        Assert.Equal(ProviderTranslationStatus.Completed, card.Status);
        Assert.Equal("Reading OCR text from screenshot...", card.ReasoningText);
        Assert.Equal("视觉语言模型截图翻译", card.ContentText);
        Assert.True(card.ElapsedMs >= 0);
        Assert.NotNull(card.Usage);
        Assert.Equal(136, card.Usage!.TotalTokens);
        Assert.Contains("136 tok", card.MetricsSummary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("missing-vlm-id")]
    public async Task TranslateScreenshotAsync_WhenPrimaryVlmMissingOrEmpty_ShowsLocalizedGuidanceWithoutInvokingAdapter(
        string? primaryVlmId)
    {
        var config = CreateTestConfig(
            primaryVlmProviderId: primaryVlmId ?? string.Empty,
            CreateProvider("deepseek-text", "deepseek", "DeepSeek", LlmProtocolKind.OpenAICompatible, "deepseek-chat", sortOrder: 0, isEnabled: true, supportsVision: false));

        var adapter = new RecordingVisionAdapter([new LlmStreamChunk(ContentDelta: "should not run")]);
        var vm = CreateViewModel(config, adapter, new InlineUiDispatcher(), LocalizationService.EnglishUnitedStates);

        await vm.TranslateScreenshotAsync(SamplePngBytes);

        Assert.Equal(0, adapter.VisionCallCount);
        Assert.Equal(0, adapter.ChatCallCount);
        Assert.Empty(vm.Cards);
        Assert.False(vm.IsTranslating);
        Assert.True(vm.HasScreenshotNotice);
        Assert.False(string.IsNullOrWhiteSpace(vm.ScreenshotNotice));
        Assert.NotEqual("Screenshot.NoPrimaryVlm", vm.ScreenshotNotice);
    }

    [Fact]
    public async Task TranslateScreenshotAsync_WhenPrimaryVlmDisabled_ShowsLocalizedChineseGuidanceWithoutInvokingAdapter()
    {
        var config = CreateTestConfig(
            primaryVlmProviderId: "gemini-vlm",
            CreateProvider("gemini-vlm", "gemini", "Gemini Vision", LlmProtocolKind.GeminiNative, "gemini-2.5-flash", sortOrder: 0, isEnabled: false, supportsVision: true));
        config.UiLanguage = LocalizationService.ChineseSimplified;

        var adapter = new RecordingVisionAdapter([new LlmStreamChunk(ContentDelta: "should not run")]);
        var vm = CreateViewModel(config, adapter, new InlineUiDispatcher(), LocalizationService.ChineseSimplified);

        await vm.TranslateScreenshotAsync(SamplePngBytes);

        Assert.Equal(0, adapter.VisionCallCount);
        Assert.Equal(0, adapter.ChatCallCount);
        Assert.Empty(vm.Cards);
        Assert.False(vm.IsTranslating);
        Assert.True(vm.HasScreenshotNotice);
        Assert.False(string.IsNullOrWhiteSpace(vm.ScreenshotNotice));
        Assert.NotEqual("Screenshot.NoPrimaryVlm", vm.ScreenshotNotice);
    }

    [Fact]
    public async Task TranslateScreenshotAsync_WithEmptyImageBytes_ReturnsWithoutMutatingStateOrCallingAdapter()
    {
        var config = CreateTestConfig(
            primaryVlmProviderId: "gemini-vlm",
            CreateProvider("gemini-vlm", "gemini", "Gemini Vision", LlmProtocolKind.GeminiNative, "gemini-2.5-flash", sortOrder: 0, isEnabled: true, supportsVision: true));

        var adapter = new RecordingVisionAdapter([new LlmStreamChunk(ContentDelta: "should not run")]);
        var vm = CreateViewModel(config, adapter, new InlineUiDispatcher(), LocalizationService.EnglishUnitedStates);

        await vm.TranslateScreenshotAsync([]);

        Assert.Equal(0, adapter.VisionCallCount);
        Assert.Empty(vm.Cards);
        Assert.False(vm.HasScreenshotNotice);
        Assert.False(vm.IsTranslating);
    }

    private MainWindowViewModel CreateViewModel(
        AppConfig config,
        ILlmProtocolAdapter adapter,
        IUiDispatcher dispatcher,
        string uiLanguage)
    {
        var store = new JsonConfigStore(_configPath, () => config);
        var localization = new LocalizationService(uiLanguage);
        var appState = new AppStateService(store, localization, dispatcher, config);
        var gateway = new LlmGateway([adapter]);
        var pipeline = new TranslationPipeline(gateway, () => appState.Config);
        var clipboard = new FakeClipboardService();
        var tts = new FakeTtsService();

        return new MainWindowViewModel(appState, pipeline, clipboard, tts, dispatcher);
    }

    private static AppConfig CreateTestConfig(string primaryVlmProviderId, params ProviderConfig[] providers) => new()
    {
        UiLanguage = LocalizationService.EnglishUnitedStates,
        PrimaryLanguage = LanguageCode.ChineseSimplified,
        SecondaryLanguage = LanguageCode.English,
        PrimaryVlmProviderId = primaryVlmProviderId,
        Providers = [.. providers],
        Scenes = AppStateService.CreateDefaultScenes()
    };

    private static ProviderConfig CreateProvider(
        string id,
        string presetId,
        string displayName,
        LlmProtocolKind protocol,
        string model,
        int sortOrder,
        bool isEnabled,
        bool supportsVision) => new()
    {
        Id = id,
        PresetId = presetId,
        DisplayName = displayName,
        Protocol = protocol,
        BaseUrl = "https://example.invalid/v1",
        ApiKey = "sk-test",
        Model = model,
        IsEnabled = isEnabled,
        SortOrder = sortOrder,
        SupportsVision = supportsVision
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
        public Task<string?> GetTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
    }

    private sealed class FakeTtsService : IPlatformTtsService
    {
        public Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingVisionAdapter : ILlmProtocolAdapter
    {
        private readonly IReadOnlyList<LlmStreamChunk> _chunks;

        public RecordingVisionAdapter(IReadOnlyList<LlmStreamChunk> chunks)
        {
            _chunks = chunks;
        }

        public int ChatCallCount { get; private set; }
        public int VisionCallCount { get; private set; }
        public string? LastProviderId { get; private set; }
        public string? LastMimeType { get; private set; }
        public byte[]? LastImageBytes { get; private set; }

        public bool CanHandle(LlmProtocolKind protocol) => true;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatCallCount++;
            await Task.CompletedTask;
            yield break;
        }

        public async IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
            ProviderConfig provider,
            byte[] imageBytes,
            string mimeType,
            IReadOnlyList<ChatMessageItem> messages,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            VisionCallCount++;
            LastProviderId = provider.Id;
            LastMimeType = mimeType;
            LastImageBytes = imageBytes;

            await Task.Yield();
            foreach (var chunk in _chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return chunk;
            }
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(
            ProviderConfig provider,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
}
