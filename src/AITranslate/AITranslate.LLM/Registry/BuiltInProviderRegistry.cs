using AITranslate.Core.Models;

namespace AITranslate.LLM.Registry;

public static class BuiltInProviderRegistry
{
    public const string CustomPresetId = "custom";

    public static IReadOnlyList<ProviderPreset> All { get; } =
    [
        new ProviderPreset(
            Id: "deepseek",
            DisplayName: "DeepSeek",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://api.deepseek.com/v1",
            DefaultModel: "deepseek-chat",
            RecommendedModels: ["deepseek-chat", "deepseek-reasoner"],
            SupportsVision: false,
            SupportsTts: false),

        new ProviderPreset(
            Id: "gemini",
            DisplayName: "Gemini",
            Protocol: LlmProtocolKind.GeminiNative,
            DefaultBaseUrl: "https://generativelanguage.googleapis.com",
            DefaultModel: "gemini-2.5-flash",
            RecommendedModels: ["gemini-2.5-flash", "gemini-2.5-pro", "gemini-2.0-flash"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "claude",
            DisplayName: "Claude",
            Protocol: LlmProtocolKind.ClaudeNative,
            DefaultBaseUrl: "https://api.anthropic.com",
            DefaultModel: "claude-sonnet-4-20250514",
            RecommendedModels: ["claude-sonnet-4-20250514", "claude-3-7-sonnet-20250219", "claude-3-5-haiku-20241022"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "openai",
            DisplayName: "OpenAI",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://api.openai.com/v1",
            DefaultModel: "gpt-4o-mini",
            RecommendedModels: ["gpt-4o-mini", "gpt-4o", "gpt-4.1-mini", "o4-mini"],
            SupportsVision: true,
            SupportsTts: true),

        new ProviderPreset(
            Id: "qwen",
            DisplayName: "Qwen (DashScope)",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://dashscope.aliyuncs.com/compatible-mode/v1",
            DefaultModel: "qwen-plus",
            RecommendedModels: ["qwen-plus", "qwen-turbo", "qwen-max", "qwen-vl-max"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "doubao",
            DisplayName: "Doubao (Volcengine)",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://ark.cn-beijing.volces.com/api/v3",
            DefaultModel: "doubao-1-5-pro-32k-250115",
            RecommendedModels: ["doubao-1-5-pro-32k-250115", "doubao-1-5-lite-32k-250115", "doubao-1-5-vision-pro-32k-250115"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "siliconflow",
            DisplayName: "SiliconFlow",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://api.siliconflow.cn/v1",
            DefaultModel: "Qwen/Qwen2.5-72B-Instruct",
            RecommendedModels: ["Qwen/Qwen2.5-72B-Instruct", "deepseek-ai/DeepSeek-V3", "deepseek-ai/DeepSeek-R1"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "openrouter",
            DisplayName: "OpenRouter",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://openrouter.ai/api/v1",
            DefaultModel: "openai/gpt-4o-mini",
            RecommendedModels: ["openai/gpt-4o-mini", "anthropic/claude-3.5-sonnet", "google/gemini-2.5-flash", "deepseek/deepseek-chat"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "groq",
            DisplayName: "Groq",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://api.groq.com/openai/v1",
            DefaultModel: "llama-3.3-70b-versatile",
            RecommendedModels: ["llama-3.3-70b-versatile", "llama-3.1-8b-instant", "deepseek-r1-distill-llama-70b"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "glm",
            DisplayName: "GLM (ZhipuAI)",
            Protocol: LlmProtocolKind.OpenAICompatible,
            DefaultBaseUrl: "https://open.bigmodel.cn/api/paas/v4",
            DefaultModel: "glm-4-plus",
            RecommendedModels: ["glm-4-plus", "glm-4-air", "glm-4-flash", "glm-4v-plus"],
            SupportsVision: true,
            SupportsTts: false),

        new ProviderPreset(
            Id: "ollama",
            DisplayName: "Ollama",
            Protocol: LlmProtocolKind.Ollama,
            DefaultBaseUrl: "http://localhost:11434",
            DefaultModel: "qwen2.5:7b",
            RecommendedModels: ["qwen2.5:7b", "llama3.2", "deepseek-r1:8b", "llava"],
            SupportsVision: true,
            SupportsTts: false)
    ];

    public static ProviderPreset? FindById(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return null;
        }

        foreach (var preset in All)
        {
            if (string.Equals(preset.Id, presetId, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return null;
    }

    public static List<ProviderConfig> CreateDefaultConfigs()
    {
        var configs = new List<ProviderConfig>(All.Count);
        for (var i = 0; i < All.Count; i++)
        {
            var preset = All[i];
            configs.Add(new ProviderConfig
            {
                Id = preset.Id,
                PresetId = preset.Id,
                DisplayName = preset.DisplayName,
                Protocol = preset.Protocol,
                BaseUrl = preset.DefaultBaseUrl,
                Model = preset.DefaultModel,
                AvailableModels = [.. preset.RecommendedModels],
                IsEnabled = false,
                SortOrder = i,
                SupportsVision = preset.SupportsVision
            });
        }

        return configs;
    }

    public static ProviderConfig CreateCustomConfig(
        string displayName,
        string baseUrl,
        string model,
        LlmProtocolKind protocol = LlmProtocolKind.OpenAICompatible,
        string apiKey = "",
        bool supportsVision = false,
        string? id = null,
        int sortOrder = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        var normalizedModel = model?.Trim() ?? string.Empty;
        return new ProviderConfig
        {
            Id = string.IsNullOrWhiteSpace(id) ? $"custom-{Guid.NewGuid():N}" : id.Trim(),
            PresetId = CustomPresetId,
            DisplayName = displayName.Trim(),
            Protocol = protocol,
            BaseUrl = baseUrl.Trim(),
            ApiKey = apiKey ?? string.Empty,
            Model = normalizedModel,
            AvailableModels = string.IsNullOrWhiteSpace(normalizedModel) ? [] : [normalizedModel],
            IsEnabled = true,
            SortOrder = sortOrder,
            SupportsVision = supportsVision
        };
    }
}
