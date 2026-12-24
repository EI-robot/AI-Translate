using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;

namespace AITranslate.LLM.Protocols;

public sealed class GeminiNativeAdapter : ILlmProtocolAdapter
{
    private const string ApiKeyHeader = "x-goog-api-key";
    private const string ModelsPrefix = "models/";

    private readonly HttpClient _httpClient;

    public GeminiNativeAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public bool CanHandle(LlmProtocolKind protocol) =>
        protocol == LlmProtocolKind.GeminiNative;

    public IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(messages);

        return StreamGenerateContentAsync(provider, messages, imageBytes: null, mimeType: null, cancellationToken);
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

        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
        }

        return StreamGenerateContentAsync(provider, messages, imageBytes, mimeType.Trim(), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var url = BuildGeminiUrl(provider.BaseUrl, "/models", allowRawOverride: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyApiKeyHeader(request, provider.ApiKey);

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await AdapterProtocolHelpers.EnsureSuccessAsync(
            response, "Gemini", url, provider.ApiKey, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("models", out var modelsElement) ||
            modelsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in modelsElement.EnumerateArray())
        {
            var rawName = AdapterProtocolHelpers.TryGetString(item, "name");
            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            var normalized = StripModelsPrefix(rawName.Trim());
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                ids.Add(normalized);
            }
        }

        var sorted = ids.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    private async IAsyncEnumerable<LlmStreamChunk> StreamGenerateContentAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        byte[]? imageBytes,
        string? mimeType,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Model);

        var normalizedModel = StripModelsPrefix(provider.Model.Trim());
        var escapedModel = Uri.EscapeDataString(normalizedModel);
        var url = BuildGeminiUrl(provider.BaseUrl, $"/models/{escapedModel}:streamGenerateContent?alt=sse", allowRawOverride: true);

        var payload = BuildGenerateContentPayload(provider, messages, imageBytes, mimeType);
        using var request = CreateJsonPostRequest(url, provider.ApiKey, payload);
        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await AdapterProtocolHelpers.EnsureSuccessAsync(
            response, "Gemini", url, provider.ApiKey, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (!AdapterProtocolHelpers.TryExtractSseData(line, out var data))
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            if (AdapterProtocolHelpers.TryExtractErrorMessage(root, out var streamError))
            {
                var safeError = AdapterProtocolHelpers.RedactSecret(streamError, provider.ApiKey);
                throw new InvalidOperationException($"Gemini streaming error: {safeError}");
            }

            var (contentDelta, reasoningDelta) = ExtractCandidateDeltas(root);
            if (contentDelta is null && reasoningDelta is null &&
                TryGetPromptBlockReason(root, out var blockReason))
            {
                var safeReason = AdapterProtocolHelpers.RedactSecret(blockReason, provider.ApiKey);
                throw new InvalidOperationException($"Gemini request blocked: {safeReason}");
            }

            var usage = TryParseUsage(root);

            if (contentDelta is not null || reasoningDelta is not null || usage is not null)
            {
                yield return new LlmStreamChunk(
                    ContentDelta: contentDelta,
                    ReasoningDelta: reasoningDelta,
                    Usage: usage);
            }
        }
    }

    private static JsonObject BuildGenerateContentPayload(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        byte[]? imageBytes,
        string? mimeType)
    {
        var payload = new JsonObject();

        var systemParts = new List<string>();
        var nonSystemMessages = new List<ChatMessageItem>();
        foreach (var msg in messages)
        {
            if (string.Equals(msg.Role, "system", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(msg.Content))
                {
                    systemParts.Add(msg.Content);
                }
            }
            else
            {
                nonSystemMessages.Add(msg);
            }
        }

        if (systemParts.Count > 0)
        {
            payload["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["text"] = string.Join("\n\n", systemParts)
                    }
                }
            };
        }

        var contents = new JsonArray();
        var lastUserIndex = -1;
        if (imageBytes is not null)
        {
            for (var i = nonSystemMessages.Count - 1; i >= 0; i--)
            {
                if (!IsModelRole(nonSystemMessages[i].Role))
                {
                    lastUserIndex = i;
                    break;
                }
            }
        }

        var base64Image = imageBytes is not null ? Convert.ToBase64String(imageBytes) : null;

        for (var i = 0; i < nonSystemMessages.Count; i++)
        {
            var msg = nonSystemMessages[i];
            var role = IsModelRole(msg.Role) ? "model" : "user";
            var parts = new JsonArray();

            if (!string.IsNullOrEmpty(msg.Content) || i != lastUserIndex)
            {
                parts.Add(new JsonObject
                {
                    ["text"] = msg.Content
                });
            }

            if (i == lastUserIndex && base64Image is not null && mimeType is not null)
            {
                parts.Add(CreateInlineDataPart(mimeType, base64Image));
            }

            contents.Add(new JsonObject
            {
                ["role"] = role,
                ["parts"] = parts
            });
        }

        if (base64Image is not null && mimeType is not null && lastUserIndex < 0)
        {
            contents.Add(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray
                {
                    CreateInlineDataPart(mimeType, base64Image)
                }
            });
        }

        payload["contents"] = contents;

        if (provider.SendTemperature)
        {
            payload["generationConfig"] = new JsonObject
            {
                ["temperature"] = provider.Temperature
            };
        }

        AdapterProtocolHelpers.MergeExtraBody(payload, provider.ExtraBodyJson);
        return payload;
    }

    private static JsonObject CreateInlineDataPart(string mimeType, string base64Data) =>
        new()
        {
            ["inlineData"] = new JsonObject
            {
                ["mimeType"] = mimeType,
                ["data"] = base64Data
            }
        };

    private static bool IsModelRole(string role) =>
        string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "model", StringComparison.OrdinalIgnoreCase);

    private static string BuildGeminiUrl(string baseUrl, string pathAfterVersion, bool allowRawOverride)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        var trimmedBase = baseUrl.Trim();
        if (allowRawOverride && trimmedBase.EndsWith('#'))
        {
            return trimmedBase[..^1];
        }

        if (trimmedBase.EndsWith('#'))
        {
            trimmedBase = trimmedBase[..^1].Trim();
        }

        if (!allowRawOverride)
        {
            var queryIndex = trimmedBase.IndexOf('?');
            if (queryIndex >= 0)
            {
                trimmedBase = trimmedBase[..queryIndex];
            }

            var modelsSegmentIndex = trimmedBase.IndexOf("/models/", StringComparison.OrdinalIgnoreCase);
            if (modelsSegmentIndex >= 0)
            {
                trimmedBase = trimmedBase[..modelsSegmentIndex];
            }
        }

        var cleanBase = trimmedBase.TrimEnd('/');
        if (cleanBase.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase) ||
            cleanBase.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return cleanBase + pathAfterVersion;
        }

        return cleanBase + "/v1beta" + pathAfterVersion;
    }

    private static bool TryGetPromptBlockReason(JsonElement root, out string reason)
    {
        if (root.TryGetProperty("promptFeedback", out var promptFeedback) &&
            promptFeedback.ValueKind == JsonValueKind.Object)
        {
            var blockReason = AdapterProtocolHelpers.TryGetString(promptFeedback, "blockReason");
            if (!string.IsNullOrWhiteSpace(blockReason))
            {
                var detail = AdapterProtocolHelpers.TryGetString(promptFeedback, "blockReasonMessage");
                reason = string.IsNullOrWhiteSpace(detail)
                    ? blockReason
                    : $"{blockReason} ({detail})";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private static string StripModelsPrefix(string modelName) =>
        modelName.StartsWith(ModelsPrefix, StringComparison.OrdinalIgnoreCase)
            ? modelName[ModelsPrefix.Length..]
            : modelName;

    private static (string? ContentDelta, string? ReasoningDelta) ExtractCandidateDeltas(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return (null, null);
        }

        var firstCandidate = candidates[0];
        if (!firstCandidate.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return (null, null);
        }

        StringBuilder? contentBuilder = null;
        StringBuilder? reasoningBuilder = null;

        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var text = AdapterProtocolHelpers.TryGetString(part, "text");
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var isThought = part.TryGetProperty("thought", out var thoughtProp) &&
                            thoughtProp.ValueKind == JsonValueKind.True;

            if (isThought)
            {
                reasoningBuilder ??= new StringBuilder();
                reasoningBuilder.Append(text);
            }
            else
            {
                contentBuilder ??= new StringBuilder();
                contentBuilder.Append(text);
            }
        }

        return (
            contentBuilder?.ToString(),
            reasoningBuilder?.ToString());
    }

    private static LlmUsage? TryParseUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) ||
            usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var promptTokens = AdapterProtocolHelpers.TryGetInt32(usage, "promptTokenCount");
        var candidatesTokens = AdapterProtocolHelpers.TryGetInt32(usage, "candidatesTokenCount");
        var totalTokens = AdapterProtocolHelpers.TryGetInt32(usage, "totalTokenCount");

        if (promptTokens is null && candidatesTokens is null && totalTokens is null)
        {
            return null;
        }

        var input = promptTokens ?? 0;
        var output = candidatesTokens ?? 0;
        var total = totalTokens ?? (input + output);
        return new LlmUsage(input, output, total);
    }

    private static HttpRequestMessage CreateJsonPostRequest(string url, string apiKey, JsonObject payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        ApplyApiKeyHeader(request, apiKey);
        return request;
    }

    private static void ApplyApiKeyHeader(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey.Trim());
        }
    }
}
