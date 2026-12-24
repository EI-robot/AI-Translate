using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;
using AITranslate.LLM.Reasoning;
using AITranslate.LLM.Registry;

namespace AITranslate.Tests.LLM;

public sealed class RegistryAndReasoningTests
{
    private static readonly string[] ExpectedPresetIds =
    [
        "deepseek",
        "gemini",
        "claude",
        "openai",
        "qwen",
        "doubao",
        "siliconflow",
        "openrouter",
        "groq",
        "glm",
        "ollama"
    ];

    [Fact]
    public void BuiltInProviderRegistry_ContainsExactlyTheElevenRequiredPresets_WithValidDefaults()
    {
        var presets = BuiltInProviderRegistry.All;

        Assert.Equal(11, presets.Count);
        Assert.Equal(
            ExpectedPresetIds.OrderBy(id => id, StringComparer.Ordinal),
            presets.Select(p => p.Id).OrderBy(id => id, StringComparer.Ordinal));

        foreach (var preset in presets)
        {
            Assert.False(string.IsNullOrWhiteSpace(preset.DisplayName), $"Preset {preset.Id} must have a DisplayName.");
            Assert.True(
                Uri.TryCreate(preset.DefaultBaseUrl, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps),
                $"Preset {preset.Id} has invalid DefaultBaseUrl: {preset.DefaultBaseUrl}");
            Assert.False(string.IsNullOrWhiteSpace(preset.DefaultModel), $"Preset {preset.Id} must have a DefaultModel.");
            Assert.NotEmpty(preset.RecommendedModels);
            Assert.Contains(preset.DefaultModel, preset.RecommendedModels);
        }
    }

    [Fact]
    public void BuiltInProviderRegistry_AssignsNativeProtocolsToGeminiClaudeAndOllama()
    {
        var byId = BuiltInProviderRegistry.All.ToDictionary(p => p.Id, StringComparer.Ordinal);

        Assert.Equal(LlmProtocolKind.GeminiNative, byId["gemini"].Protocol);
        Assert.Equal(LlmProtocolKind.ClaudeNative, byId["claude"].Protocol);
        Assert.Equal(LlmProtocolKind.Ollama, byId["ollama"].Protocol);

        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["deepseek"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["openai"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["qwen"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["doubao"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["siliconflow"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["openrouter"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["groq"].Protocol);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, byId["glm"].Protocol);
        Assert.True(byId["openai"].SupportsTts);
    }

    [Fact]
    public void BuiltInProviderRegistry_CreateDefaultConfigs_ProducesElevenConfiguredProviders()
    {
        var configs = BuiltInProviderRegistry.CreateDefaultConfigs();

        Assert.Equal(11, configs.Count);
        for (var i = 0; i < configs.Count; i++)
        {
            var preset = BuiltInProviderRegistry.All[i];
            var config = configs[i];

            Assert.Equal(preset.Id, config.Id);
            Assert.Equal(preset.Id, config.PresetId);
            Assert.Equal(preset.DisplayName, config.DisplayName);
            Assert.Equal(preset.Protocol, config.Protocol);
            Assert.Equal(preset.DefaultBaseUrl, config.BaseUrl);
            Assert.Equal(preset.DefaultModel, config.Model);
            Assert.Equal(preset.RecommendedModels, config.AvailableModels);
            Assert.Equal(preset.SupportsVision, config.SupportsVision);
            Assert.False(config.IsEnabled);
            Assert.Equal(i, config.SortOrder);
        }
    }

    [Fact]
    public void BuiltInProviderRegistry_CreateCustomConfig_CreatesCustomProvider()
    {
        var config = BuiltInProviderRegistry.CreateCustomConfig(
            displayName: "My Local vLLM",
            baseUrl: "http://localhost:8000/v1",
            model: "Qwen/Qwen2.5-14B-Instruct",
            protocol: LlmProtocolKind.OpenAICompatible,
            apiKey: "secret",
            supportsVision: true);

        Assert.False(string.IsNullOrWhiteSpace(config.Id));
        Assert.Equal("custom", config.PresetId);
        Assert.Equal("My Local vLLM", config.DisplayName);
        Assert.Equal(LlmProtocolKind.OpenAICompatible, config.Protocol);
        Assert.Equal("http://localhost:8000/v1", config.BaseUrl);
        Assert.Equal("secret", config.ApiKey);
        Assert.Equal("Qwen/Qwen2.5-14B-Instruct", config.Model);
        Assert.Contains("Qwen/Qwen2.5-14B-Instruct", config.AvailableModels);
        Assert.True(config.SupportsVision);
        Assert.True(config.IsEnabled);
    }

    [Fact]
    public void LlmContracts_ExposeExpectedTypesAndUsageModel()
    {
        var usage = new LlmUsage(InputTokens: 120, OutputTokens: 45, TotalTokens: 165);
        var chunk = new LlmStreamChunk(ContentDelta: "Hello", ReasoningDelta: null, Usage: usage);

        Assert.Equal("Hello", chunk.ContentDelta);
        Assert.Null(chunk.ReasoningDelta);
        Assert.Equal(165, chunk.Usage!.TotalTokens);
        Assert.True(typeof(ILlmProtocolAdapter).IsInterface);
        Assert.True(typeof(ILlmTtsAdapter).IsInterface);
    }

    [Fact]
    public void ReasoningStreamSplitter_PlainTextWithoutTags_PassesStraightToContent()
    {
        var splitter = new ReasoningStreamSplitter();

        var (c1, r1) = splitter.Feed("Hello, ");
        var (c2, r2) = splitter.Feed("world!");
        var (c3, r3) = splitter.Flush();

        Assert.Equal("Hello, world!", c1 + c2 + c3);
        Assert.Equal(string.Empty, r1 + r2 + r3);
    }

    [Fact]
    public void ReasoningStreamSplitter_CompleteThinkBlock_SeparatesReasoningAndContent()
    {
        var splitter = new ReasoningStreamSplitter();

        var (c1, r1) = splitter.Feed("<think>step 1</think>译文");
        var (c2, r2) = splitter.Flush();

        Assert.Equal("译文", c1 + c2);
        Assert.Equal("step 1", r1 + r2);
    }

    [Fact]
    public void ReasoningStreamSplitter_ChunkBoundarySplits_NeverLeakTagCharactersIntoContent()
    {
        var splitter = new ReasoningStreamSplitter();
        string[] chunks = ["<th", "ink>思考", "内容</thi", "nk>最终译文"];

        var allContent = string.Empty;
        var allReasoning = string.Empty;

        foreach (var chunk in chunks)
        {
            var (c, r) = splitter.Feed(chunk);
            Assert.DoesNotContain("<", c, StringComparison.Ordinal);
            Assert.DoesNotContain(">", c, StringComparison.Ordinal);
            allContent += c;
            allReasoning += r;
        }

        var (fc, fr) = splitter.Flush();
        allContent += fc;
        allReasoning += fr;

        Assert.Equal("最终译文", allContent);
        Assert.Equal("思考内容", allReasoning);
    }

    [Fact]
    public void ReasoningStreamSplitter_CharacterByCharacterStream_ProducesExactSplit()
    {
        var splitter = new ReasoningStreamSplitter();
        const string input = "<think>思考内容</think>最终译文";

        var allContent = string.Empty;
        var allReasoning = string.Empty;

        foreach (var ch in input)
        {
            var (c, r) = splitter.Feed(ch.ToString());
            Assert.DoesNotContain("<", c, StringComparison.Ordinal);
            Assert.DoesNotContain(">", c, StringComparison.Ordinal);
            allContent += c;
            allReasoning += r;
        }

        var (fc, fr) = splitter.Flush();
        allContent += fc;
        allReasoning += fr;

        Assert.Equal("最终译文", allContent);
        Assert.Equal("思考内容", allReasoning);
    }

    [Fact]
    public void ReasoningStreamSplitter_AbortedMidThink_FlushesBufferedTextToReasoningNeverContent()
    {
        var splitter = new ReasoningStreamSplitter();

        var (c1, r1) = splitter.Feed("<think>partial reasoning");
        var (c2, r2) = splitter.Feed(" still thinking</thi");
        var (fc, fr) = splitter.Flush();

        Assert.Equal(string.Empty, c1 + c2 + fc);
        Assert.Equal("partial reasoning still thinking</thi", r1 + r2 + fr);
    }

    [Fact]
    public void ReasoningStreamSplitter_HandlesAngleBracketsInsideReasoningAndBeforeOpenTag()
    {
        var splitter = new ReasoningStreamSplitter();

        var (c1, r1) = splitter.Feed("<<think>a <");
        var (c2, r2) = splitter.Feed(" b</think>done");
        var (fc, fr) = splitter.Flush();

        Assert.Equal("<done", c1 + c2 + fc);
        Assert.Equal("a < b", r1 + r2 + fr);
    }
}
