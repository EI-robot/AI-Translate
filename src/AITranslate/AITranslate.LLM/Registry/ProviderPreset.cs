using AITranslate.Core.Models;

namespace AITranslate.LLM.Registry;

public sealed record ProviderPreset(
    string Id,
    string DisplayName,
    LlmProtocolKind Protocol,
    string DefaultBaseUrl,
    string DefaultModel,
    IReadOnlyList<string> RecommendedModels,
    bool SupportsVision,
    bool SupportsTts);
