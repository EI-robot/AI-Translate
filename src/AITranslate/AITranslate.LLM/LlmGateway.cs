using System.Diagnostics;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Protocols;

namespace AITranslate.LLM;

public sealed record ConnectionTestResult(
    bool Success,
    long ElapsedMs,
    int ModelCount = 0,
    IReadOnlyList<string>? Models = null,
    string? ErrorMessage = null);

public sealed class LlmGateway : ILlmTtsAdapter
{
    private readonly IReadOnlyList<ILlmProtocolAdapter> _adapters;
    private readonly ILlmTtsAdapter? _ttsAdapter;

    public LlmGateway(HttpClient httpClient)
        : this(CreateDefaultAdapters(httpClient ?? throw new ArgumentNullException(nameof(httpClient))))
    {
    }

    public LlmGateway(
        IEnumerable<ILlmProtocolAdapter> adapters,
        ILlmTtsAdapter? ttsAdapter = null)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        _adapters = adapters.ToList();
        _ttsAdapter = ttsAdapter ?? _adapters.OfType<ILlmTtsAdapter>().FirstOrDefault();
    }

    public ILlmProtocolAdapter ResolveAdapter(LlmProtocolKind protocol)
    {
        foreach (var adapter in _adapters)
        {
            if (adapter.CanHandle(protocol))
            {
                return adapter;
            }
        }

        throw new NotSupportedException($"No LLM protocol adapter is registered for protocol '{protocol}'.");
    }

    public IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(messages);

        var adapter = ResolveAdapter(provider.Protocol);
        return adapter.StreamChatAsync(provider, messages, cancellationToken);
    }

    public IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
        ProviderConfig provider,
        byte[] imageBytes,
        string mimeType,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(imageBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        ArgumentNullException.ThrowIfNull(messages);

        var adapter = ResolveAdapter(provider.Protocol);
        return adapter.StreamVisionAsync(provider, imageBytes, mimeType, messages, cancellationToken);
    }

    public Task<IReadOnlyList<string>> ListModelsAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var adapter = ResolveAdapter(provider.Protocol);
        return adapter.ListModelsAsync(provider, cancellationToken);
    }

    public Task<byte[]> SynthesizeAsync(
        ProviderConfig provider,
        string text,
        string? voice = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        if (_ttsAdapter is null)
        {
            throw new NotSupportedException("No TTS adapter is registered in LlmGateway.");
        }

        return _ttsAdapter.SynthesizeAsync(provider, text, voice, cancellationToken);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var models = await ListModelsAsync(provider, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            return new ConnectionTestResult(
                Success: true,
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                ModelCount: models.Count,
                Models: models,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new ConnectionTestResult(
                Success: false,
                ElapsedMs: stopwatch.ElapsedMilliseconds,
                ModelCount: 0,
                Models: null,
                ErrorMessage: ex.Message);
        }
    }

    private static IReadOnlyList<ILlmProtocolAdapter> CreateDefaultAdapters(HttpClient httpClient) =>
    [
        new OpenAICompatibleAdapter(httpClient),
        new GeminiNativeAdapter(httpClient),
        new ClaudeNativeAdapter(httpClient),
        new OllamaAdapter(httpClient)
    ];
}
