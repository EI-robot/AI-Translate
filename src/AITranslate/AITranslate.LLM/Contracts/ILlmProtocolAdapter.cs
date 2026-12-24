using AITranslate.Core.Models;

namespace AITranslate.LLM.Contracts;

public interface ILlmProtocolAdapter
{
    bool CanHandle(LlmProtocolKind protocol);

    IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListModelsAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<LlmStreamChunk> StreamVisionAsync(
        ProviderConfig provider,
        byte[] imageBytes,
        string mimeType,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default);
}

public interface ILlmTtsAdapter
{
    Task<byte[]> SynthesizeAsync(
        ProviderConfig provider,
        string text,
        string? voice = null,
        CancellationToken cancellationToken = default);
}
