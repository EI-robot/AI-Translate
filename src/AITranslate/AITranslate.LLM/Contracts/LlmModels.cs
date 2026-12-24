namespace AITranslate.LLM.Contracts;

public sealed record LlmUsage(
    int InputTokens,
    int OutputTokens,
    int TotalTokens);

public sealed record LlmStreamChunk(
    string? ContentDelta = null,
    string? ReasoningDelta = null,
    LlmUsage? Usage = null);
