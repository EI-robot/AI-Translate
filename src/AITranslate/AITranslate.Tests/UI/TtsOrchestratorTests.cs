using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.Desktop.Platforms;
using AITranslate.LLM;
using AITranslate.LLM.Contracts;
using AITranslate.UI.Services;
using AITranslate.UI.ViewModels;

namespace AITranslate.Tests.UI;

public sealed class TtsOrchestratorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public TtsOrchestratorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"aitranslate-tts-tests-{Guid.NewGuid():N}");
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
    public async Task SpeakAsync_WhenSystemOfflineMode_CallsPlatformTtsService()
    {
        var config = CreateConfig(TtsMode.SystemOffline, ttsProviderId: "openai-tts");
        var offlineTts = new RecordingPlatformTtsService();
        var llmTts = new RecordingLlmTtsAdapter([1, 2, 3]);
        var audioPlayer = new RecordingAudioPlayer();

        var orchestrator = new TtsOrchestrator(offlineTts, llmTts, audioPlayer, () => config);

        await orchestrator.SpeakAsync("Hello robotics", "en");

        Assert.Equal(1, offlineTts.SpeakCallCount);
        Assert.Equal("Hello robotics", offlineTts.LastText);
        Assert.Equal("en", offlineTts.LastLanguageCode);
        Assert.Equal(0, llmTts.SynthesizeCallCount);
        Assert.Equal(0, audioPlayer.PlayCallCount);
    }

    [Fact]
    public async Task SpeakAsync_WhenLlmApiMode_WithValidProvider_SynthesizesAndPlaysAudio()
    {
        var expectedBytes = new byte[] { 0x49, 0x44, 0x33, 0x04, 0x00, 0x10 };
        var config = CreateConfig(TtsMode.LlmApi, ttsProviderId: "openai-tts");
        var offlineTts = new RecordingPlatformTtsService();
        var llmTts = new RecordingLlmTtsAdapter(expectedBytes);
        var audioPlayer = new RecordingAudioPlayer();

        var orchestrator = new TtsOrchestrator(offlineTts, llmTts, audioPlayer, () => config);

        await orchestrator.SpeakAsync("Impedance control", "en");

        Assert.Equal(1, llmTts.SynthesizeCallCount);
        Assert.Equal("openai-tts", llmTts.LastProvider?.Id);
        Assert.Equal("Impedance control", llmTts.LastText);
        Assert.Equal(1, audioPlayer.PlayCallCount);
        Assert.Equal(expectedBytes, audioPlayer.LastPlayedBytes);
        Assert.Equal(0, offlineTts.SpeakCallCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("non-existent-provider")]
    public async Task SpeakAsync_WhenLlmApiMode_WithMissingOrInvalidProviderId_FallsBackToPlatformTtsService(string? ttsProviderId)
    {
        var config = CreateConfig(TtsMode.LlmApi, ttsProviderId: ttsProviderId);
        var offlineTts = new RecordingPlatformTtsService();
        var llmTts = new RecordingLlmTtsAdapter([1, 2, 3]);
        var audioPlayer = new RecordingAudioPlayer();

        var orchestrator = new TtsOrchestrator(offlineTts, llmTts, audioPlayer, () => config);

        await orchestrator.SpeakAsync("Fallback test", "zh-CN");

        Assert.Equal(0, llmTts.SynthesizeCallCount);
        Assert.Equal(0, audioPlayer.PlayCallCount);
        Assert.Equal(1, offlineTts.SpeakCallCount);
        Assert.Equal("Fallback test", offlineTts.LastText);
        Assert.Equal("zh-CN", offlineTts.LastLanguageCode);
    }

    [Fact]
    public async Task SpeakAsync_WhenLlmApiMode_WhenAdapterThrows_FallsBackToPlatformTtsService()
    {
        var config = CreateConfig(TtsMode.LlmApi, ttsProviderId: "openai-tts");
        var offlineTts = new RecordingPlatformTtsService();
        var llmTts = new RecordingLlmTtsAdapter(exceptionToThrow: new HttpRequestException("503 Service Unavailable"));
        var audioPlayer = new RecordingAudioPlayer();

        var orchestrator = new TtsOrchestrator(offlineTts, llmTts, audioPlayer, () => config);

        await orchestrator.SpeakAsync("Recover cleanly", "en");

        Assert.Equal(1, llmTts.SynthesizeCallCount);
        Assert.Equal(0, audioPlayer.PlayCallCount);
        Assert.Equal(1, offlineTts.SpeakCallCount);
        Assert.Equal("Recover cleanly", offlineTts.LastText);
        Assert.Equal("en", offlineTts.LastLanguageCode);
    }

    [Fact]
    public async Task SpeakAsync_WhenLlmApiMode_WhenAudioPlayerThrows_FallsBackToPlatformTtsService()
    {
        var config = CreateConfig(TtsMode.LlmApi, ttsProviderId: "openai-tts");
        var offlineTts = new RecordingPlatformTtsService();
        var llmTts = new RecordingLlmTtsAdapter([0x49, 0x44, 0x33, 0x04]);
        var audioPlayer = new RecordingAudioPlayer(exceptionToThrow: new InvalidOperationException("No OS audio player available."));

        var orchestrator = new TtsOrchestrator(offlineTts, llmTts, audioPlayer, () => config);

        await orchestrator.SpeakAsync("Playback fallback", "zh-CN");

        Assert.Equal(1, llmTts.SynthesizeCallCount);
        Assert.Equal(1, audioPlayer.PlayCallCount);
        Assert.Equal(1, offlineTts.SpeakCallCount);
        Assert.Equal("Playback fallback", offlineTts.LastText);
        Assert.Equal("zh-CN", offlineTts.LastLanguageCode);
    }

    [Fact]
    public async Task StopAsync_CancelsInFlightOfflineSpeech()
    {
        var config = CreateConfig(TtsMode.SystemOffline, ttsProviderId: null);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var offlineTts = new BlockingPlatformTtsService(started, cancelled);
        var orchestrator = new TtsOrchestrator(offlineTts, llmTtsAdapter: null, audioPlayer: null, () => config);

        var speakTask = orchestrator.SpeakAsync("Long speech text", "en");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await orchestrator.StopAsync();

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await speakTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(offlineTts.StopCallCount >= 1);
    }

    [Fact]
    public async Task StopAsync_CancelsInFlightLlmPlayback_WithoutFallingBackToOffline()
    {
        var config = CreateConfig(TtsMode.LlmApi, ttsProviderId: "openai-tts");
        var offlineTts = new RecordingPlatformTtsService();
        var llmTts = new RecordingLlmTtsAdapter([0x49, 0x44, 0x33, 0x01]);
        var playStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var playCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var audioPlayer = new BlockingAudioPlayer(playStarted, playCancelled);

        var orchestrator = new TtsOrchestrator(offlineTts, llmTts, audioPlayer, () => config);

        var speakTask = orchestrator.SpeakAsync("Long synthesized speech", "en");
        await playStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await orchestrator.StopAsync();

        await playCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await speakTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(audioPlayer.StopCallCount >= 1);
        Assert.Equal(0, offlineTts.SpeakCallCount);
    }

    [Fact]
    public async Task MainWindowViewModel_RoutesSpeakSourceAndCardSpeakThroughTtsOrchestrator()
    {
        var config = CreateConfig(TtsMode.LlmApi, ttsProviderId: "openai-tts");
        var store = new JsonConfigStore(_configPath, () => config);
        var localization = new LocalizationService(LocalizationService.EnglishUnitedStates);
        var dispatcher = new InlineUiDispatcher();
        var appState = new AppStateService(store, localization, dispatcher, config);
        var gateway = new LlmGateway([new StaticTranslationAdapter("机械手控制")]);
        var pipeline = new TranslationPipeline(gateway, () => appState.Config);
        var clipboard = new StubClipboardService();
        var offlineTts = new RecordingPlatformTtsService();
        var orchestrator = new RecordingTtsOrchestrator();

        var vm = new MainWindowViewModel(appState, pipeline, clipboard, offlineTts, dispatcher, orchestrator);
        vm.SourceText = "Robot hand control";

        await vm.SpeakSourceCommand.ExecuteAsync(null);
        Assert.Single(orchestrator.SpokenCalls);
        Assert.Equal("Robot hand control", orchestrator.SpokenCalls[0].Text);

        await vm.TranslateCommand.ExecuteAsync(null);
        Assert.Single(vm.Cards);

        await vm.Cards[0].SpeakCommand.ExecuteAsync(null);
        Assert.Equal(2, orchestrator.SpokenCalls.Count);
        Assert.Equal("机械手控制", orchestrator.SpokenCalls[1].Text);
        Assert.Equal(0, offlineTts.SpeakCallCount);
    }

    [Fact]
    public void PlatformServiceFactory_CreatesTtsServiceAndAudioPlayer()
    {
        var tts = PlatformServiceFactory.CreateTtsService();
        var player = PlatformServiceFactory.CreateAudioPlayer();

        Assert.NotNull(tts);
        Assert.NotNull(player);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("WindowsTtsService", tts.GetType().Name);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.Equal("MacOsTtsService", tts.GetType().Name);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.Equal("LinuxTtsService", tts.GetType().Name);
        }
    }

    private static AppConfig CreateConfig(TtsMode mode, string? ttsProviderId) => new()
    {
        UiLanguage = LanguageCode.English,
        PrimaryLanguage = LanguageCode.ChineseSimplified,
        SecondaryLanguage = LanguageCode.English,
        TtsMode = mode,
        TtsProviderId = ttsProviderId,
        Providers =
        [
            new ProviderConfig
            {
                Id = "openai-tts",
                PresetId = "openai",
                DisplayName = "OpenAI TTS",
                Protocol = LlmProtocolKind.OpenAICompatible,
                BaseUrl = "https://api.openai.com/v1",
                ApiKey = "sk-test",
                Model = "gpt-4o-mini-tts",
                IsEnabled = true,
                SortOrder = 0
            }
        ],
        Scenes = AppStateService.CreateDefaultScenes()
    };

    private sealed class RecordingPlatformTtsService : IPlatformTtsService
    {
        public int SpeakCallCount { get; private set; }
        public int StopCallCount { get; private set; }
        public string? LastText { get; private set; }
        public string? LastLanguageCode { get; private set; }

        public Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default)
        {
            SpeakCallCount++;
            LastText = text;
            LastLanguageCode = languageCode;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingPlatformTtsService : IPlatformTtsService
    {
        private readonly TaskCompletionSource _started;
        private readonly TaskCompletionSource _cancelled;

        public BlockingPlatformTtsService(TaskCompletionSource started, TaskCompletionSource cancelled)
        {
            _started = started;
            _cancelled = cancelled;
        }

        public int StopCallCount { get; private set; }

        public async Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _cancelled.TrySetResult();
                throw;
            }
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLlmTtsAdapter : ILlmTtsAdapter
    {
        private readonly byte[] _audioBytes;
        private readonly Exception? _exceptionToThrow;

        public RecordingLlmTtsAdapter(byte[]? audioBytes = null, Exception? exceptionToThrow = null)
        {
            _audioBytes = audioBytes ?? [];
            _exceptionToThrow = exceptionToThrow;
        }

        public int SynthesizeCallCount { get; private set; }
        public ProviderConfig? LastProvider { get; private set; }
        public string? LastText { get; private set; }

        public Task<byte[]> SynthesizeAsync(
            ProviderConfig provider,
            string text,
            string? voice = null,
            CancellationToken cancellationToken = default)
        {
            SynthesizeCallCount++;
            LastProvider = provider;
            LastText = text;

            if (_exceptionToThrow is not null)
            {
                return Task.FromException<byte[]>(_exceptionToThrow);
            }

            return Task.FromResult(_audioBytes);
        }
    }

    private sealed class RecordingAudioPlayer : IAudioPlayer
    {
        private readonly Exception? _exceptionToThrow;

        public RecordingAudioPlayer(Exception? exceptionToThrow = null)
        {
            _exceptionToThrow = exceptionToThrow;
        }

        public int PlayCallCount { get; private set; }
        public int StopCallCount { get; private set; }
        public byte[]? LastPlayedBytes { get; private set; }

        public Task PlayAsync(byte[] audioBytes, CancellationToken cancellationToken = default)
        {
            PlayCallCount++;
            LastPlayedBytes = audioBytes;

            if (_exceptionToThrow is not null)
            {
                return Task.FromException(_exceptionToThrow);
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingAudioPlayer : IAudioPlayer
    {
        private readonly TaskCompletionSource _started;
        private readonly TaskCompletionSource _cancelled;

        public BlockingAudioPlayer(TaskCompletionSource started, TaskCompletionSource cancelled)
        {
            _started = started;
            _cancelled = cancelled;
        }

        public int StopCallCount { get; private set; }

        public async Task PlayAsync(byte[] audioBytes, CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _cancelled.TrySetResult();
                throw;
            }
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingTtsOrchestrator : ITtsOrchestrator
    {
        public List<(string Text, string? LangCode)> SpokenCalls { get; } = [];
        public int StopCallCount { get; private set; }

        public Task SpeakAsync(string text, string? langCode = null, CancellationToken cancellationToken = default)
        {
            SpokenCalls.Add((text, langCode));
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class StubClipboardService : IPlatformClipboardService
    {
        public Task<string?> GetTextAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
    }

    private sealed class StaticTranslationAdapter : ILlmProtocolAdapter
    {
        private readonly string _output;

        public StaticTranslationAdapter(string output) => _output = output;

        public bool CanHandle(LlmProtocolKind protocol) => true;

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            ProviderConfig provider,
            IReadOnlyList<ChatMessageItem> messages,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new LlmStreamChunk(ContentDelta: _output);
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
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
}
