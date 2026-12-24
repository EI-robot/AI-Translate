using AITranslate.Core.Config;
using AITranslate.Core.Models;
using AITranslate.Core.Platform;
using AITranslate.LLM.Contracts;

namespace AITranslate.UI.Services;

public interface ITtsOrchestrator
{
    Task SpeakAsync(string text, string? langCode = null, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IAudioPlayer
{
    Task PlayAsync(byte[] audioBytes, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public sealed class TtsOrchestrator : ITtsOrchestrator
{
    private readonly IPlatformTtsService _offlineTts;
    private readonly ILlmTtsAdapter? _llmTtsAdapter;
    private readonly IAudioPlayer? _audioPlayer;
    private readonly Func<AppConfig> _configProvider;
    private readonly object _stateLock = new();

    private CancellationTokenSource? _activeSpeechCts;

    public TtsOrchestrator(
        IPlatformTtsService offlineTts,
        ILlmTtsAdapter? llmTtsAdapter,
        IAudioPlayer? audioPlayer,
        AppStateService appState)
        : this(
            offlineTts,
            llmTtsAdapter,
            audioPlayer,
            () => (appState ?? throw new ArgumentNullException(nameof(appState))).Config)
    {
    }

    public TtsOrchestrator(
        IPlatformTtsService offlineTts,
        ILlmTtsAdapter? llmTtsAdapter,
        IAudioPlayer? audioPlayer,
        Func<AppConfig> configProvider)
    {
        _offlineTts = offlineTts ?? throw new ArgumentNullException(nameof(offlineTts));
        _llmTtsAdapter = llmTtsAdapter;
        _audioPlayer = audioPlayer;
        _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
    }

    public async Task SpeakAsync(string text, string? langCode = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Cancel any previously active speech so utterances do not overlap.
        await CancelAndStopActiveSpeechAsync(CancellationToken.None).ConfigureAwait(false);

        var speechCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_stateLock)
        {
            _activeSpeechCts = speechCts;
        }

        var token = speechCts.Token;
        try
        {
            var config = _configProvider();
            if (config.TtsMode == TtsMode.LlmApi &&
                TryResolveTtsProvider(config, out var provider) &&
                _llmTtsAdapter is not null &&
                _audioPlayer is not null)
            {
                try
                {
                    var audioBytes = await _llmTtsAdapter
                        .SynthesizeAsync(provider, text, voice: null, token)
                        .ConfigureAwait(false);

                    token.ThrowIfCancellationRequested();

                    if (audioBytes is { Length: > 0 })
                    {
                        await _audioPlayer.PlayAsync(audioBytes, token).ConfigureAwait(false);
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    // Cancelled by StopAsync() or a newer SpeakAsync() call; do not fall back to offline TTS.
                    return;
                }
                catch (Exception)
                {
                    // Fall back cleanly to offline OS TTS when LLM TTS fails or is unsupported.
                }
            }

            if (token.IsCancellationRequested)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return;
            }

            await _offlineTts.SpeakAsync(text, langCode, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Stopped cleanly via StopAsync() or superseded by a newer SpeakAsync().
        }
        finally
        {
            lock (_stateLock)
            {
                if (ReferenceEquals(_activeSpeechCts, speechCts))
                {
                    _activeSpeechCts = null;
                }
            }

            speechCts.Dispose();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        CancelAndStopActiveSpeechAsync(cancellationToken);

    private async Task CancelAndStopActiveSpeechAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? previous;
        lock (_stateLock)
        {
            previous = _activeSpeechCts;
            _activeSpeechCts = null;
        }

        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by completing SpeakAsync.
            }
        }

        try
        {
            await _offlineTts.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort stop.
        }

        if (_audioPlayer is not null)
        {
            try
            {
                await _audioPlayer.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort stop.
            }
        }
    }

    private static bool TryResolveTtsProvider(AppConfig config, out ProviderConfig provider)
    {
        provider = null!;
        if (string.IsNullOrWhiteSpace(config.TtsProviderId))
        {
            return false;
        }

        var match = config.Providers.FirstOrDefault(p =>
            p is not null &&
            string.Equals(p.Id, config.TtsProviderId, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            return false;
        }

        provider = match;
        return true;
    }
}
