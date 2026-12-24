using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AITranslate.Core.Models;
using AITranslate.LLM.Contracts;

namespace AITranslate.LLM.Protocols;

public sealed class ClaudeNativeAdapter : ILlmProtocolAdapter
{
    private const string MessagesPath = "/v1/messages";
    private const string ModelsPath = "/v1/models";
    private const string ApiKeyHeader = "x-api-key";
    private const string AnthropicVersionHeader = "anthropic-version";
    private const string AnthropicVersionValue = "2023-06-01";
    private const int DefaultMaxTokens = 4096;

    private readonly HttpClient _httpClient;

    public ClaudeNativeAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public bool CanHandle(LlmProtocolKind protocol) =>
        protocol == LlmProtocolKind.ClaudeNative;

    public IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(messages);

        return StreamMessagesAsync(provider, messages, imageBytes: null, mimeType: null, cancellationToken);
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

        return StreamMessagesAsync(provider, messages, imageBytes, mimeType.Trim(), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(
        ProviderConfig provider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var url = EndpointUrlBuilder.Build(provider.BaseUrl, ModelsPath);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyAnthropicHeaders(request, provider.ApiKey);

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, url, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("data", out var dataElement) ||
            dataElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in dataElement.EnumerateArray())
        {
            var id = TryGetString(item, "id");
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }

        var sorted = ids.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    private async IAsyncEnumerable<LlmStreamChunk> StreamMessagesAsync(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        byte[]? imageBytes,
        string? mimeType,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var url = EndpointUrlBuilder.Build(provider.BaseUrl, MessagesPath);
        var payload = BuildMessagesPayload(provider, messages, imageBytes, mimeType);

        using var request = CreateJsonPostRequest(url, provider.ApiKey, payload);
        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, url, cancellationToken).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        string? currentEvent = null;
        int? trackedInputTokens = null;
        int? trackedOutputTokens = null;
        var emittedUsage = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (line.Length == 0)
            {
                currentEvent = null;
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                currentEvent = line["event:".Length..].Trim();
                continue;
            }

            if (!TryExtractSseData(line, out var data))
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            var eventType = TryGetString(root, "type") ?? currentEvent;

            if (string.Equals(eventType, "message_start", StringComparison.Ordinal))
            {
                if (root.TryGetProperty("message", out var msgElement) &&
                    msgElement.ValueKind == JsonValueKind.Object &&
                    msgElement.TryGetProperty("usage", out var startUsage) &&
                    startUsage.ValueKind == JsonValueKind.Object)
                {
                    trackedInputTokens = TryGetInt32(startUsage, "input_tokens") ?? trackedInputTokens;
                    trackedOutputTokens = TryGetInt32(startUsage, "output_tokens") ?? trackedOutputTokens;
                }
            }
            else if (string.Equals(eventType, "content_block_delta", StringComparison.Ordinal))
            {
                if (root.TryGetProperty("delta", out var delta) &&
                    delta.ValueKind == JsonValueKind.Object)
                {
                    var deltaType = TryGetString(delta, "type");
                    if (string.Equals(deltaType, "thinking_delta", StringComparison.Ordinal))
                    {
                        var thinking = TryGetString(delta, "thinking");
                        if (!string.IsNullOrEmpty(thinking))
                        {
                            yield return new LlmStreamChunk(ReasoningDelta: thinking);
                        }
                    }
                    else if (string.Equals(deltaType, "text_delta", StringComparison.Ordinal))
                    {
                        var text = TryGetString(delta, "text");
                        if (!string.IsNullOrEmpty(text))
                        {
                            yield return new LlmStreamChunk(ContentDelta: text);
                        }
                    }
                }
            }
            else if (string.Equals(eventType, "message_delta", StringComparison.Ordinal))
            {
                if (root.TryGetProperty("usage", out var deltaUsage) &&
                    deltaUsage.ValueKind == JsonValueKind.Object)
                {
                    trackedInputTokens = TryGetInt32(deltaUsage, "input_tokens") ?? trackedInputTokens;
                    trackedOutputTokens = TryGetInt32(deltaUsage, "output_tokens") ?? trackedOutputTokens;

                    if (trackedInputTokens is not null || trackedOutputTokens is not null)
                    {
                        var input = trackedInputTokens ?? 0;
                        var output = trackedOutputTokens ?? 0;
                        emittedUsage = true;
                        yield return new LlmStreamChunk(Usage: new LlmUsage(input, output, input + output));
                    }
                }
            }
            else if (string.Equals(eventType, "error", StringComparison.Ordinal))
            {
                var errorMessage = root.TryGetProperty("error", out var errObj) &&
                                   errObj.ValueKind == JsonValueKind.Object
                    ? TryGetString(errObj, "message")
                    : null;
                throw new HttpRequestException(
                    $"Claude streaming error from '{url}': {errorMessage ?? data}");
            }
        }

        if (!emittedUsage && (trackedInputTokens is not null || trackedOutputTokens is not null))
        {
            var input = trackedInputTokens ?? 0;
            var output = trackedOutputTokens ?? 0;
            yield return new LlmStreamChunk(Usage: new LlmUsage(input, output, input + output));
        }
    }

    private static JsonObject BuildMessagesPayload(
        ProviderConfig provider,
        IReadOnlyList<ChatMessageItem> messages,
        byte[]? imageBytes,
        string? mimeType)
    {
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

        var lastUserIndex = -1;
        if (imageBytes is not null)
        {
            for (var i = nonSystemMessages.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(nonSystemMessages[i].Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    lastUserIndex = i;
                    break;
                }
            }
        }

        var base64Image = imageBytes is not null ? Convert.ToBase64String(imageBytes) : null;
        var messagesArray = new JsonArray();

        for (var i = 0; i < nonSystemMessages.Count; i++)
        {
            var msg = nonSystemMessages[i];
            var role = string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                ? "assistant"
                : "user";

            if (i == lastUserIndex && base64Image is not null && mimeType is not null)
            {
                var contentBlocks = new JsonArray
                {
                    CreateImageBlock(mimeType, base64Image)
                };

                if (!string.IsNullOrEmpty(msg.Content))
                {
                    contentBlocks.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = msg.Content
                    });
                }

                messagesArray.Add(new JsonObject
                {
                    ["role"] = role,
                    ["content"] = contentBlocks
                });
            }
            else
            {
                messagesArray.Add(new JsonObject
                {
                    ["role"] = role,
                    ["content"] = msg.Content
                });
            }
        }

        if (base64Image is not null && mimeType is not null && lastUserIndex < 0)
        {
            messagesArray.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray
                {
                    CreateImageBlock(mimeType, base64Image)
                }
            });
        }

        var payload = new JsonObject
        {
            ["model"] = provider.Model,
            ["max_tokens"] = DefaultMaxTokens,
            ["stream"] = true,
            ["messages"] = messagesArray
        };

        if (systemParts.Count > 0)
        {
            payload["system"] = string.Join("\n\n", systemParts);
        }

        if (provider.SendTemperature)
        {
            payload["temperature"] = provider.Temperature;
        }

        MergeExtraBody(payload, provider.ExtraBodyJson);
        return payload;
    }

    private static JsonObject CreateImageBlock(string mimeType, string base64Data) =>
        new()
        {
            ["type"] = "image",
            ["source"] = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = mimeType,
                ["data"] = base64Data
            }
        };

    private static HttpRequestMessage CreateJsonPostRequest(string url, string apiKey, JsonObject payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        ApplyAnthropicHeaders(request, apiKey);
        return request;
    }

    private static void ApplyAnthropicHeaders(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey.Trim());
        }

        request.Headers.TryAddWithoutValidation(AnthropicVersionHeader, AnthropicVersionValue);
    }

    private static void MergeExtraBody(JsonObject target, string? extraBodyJson)
    {
        if (string.IsNullOrWhiteSpace(extraBodyJson))
        {
            return;
        }

        var parsed = JsonNode.Parse(extraBodyJson);
        if (parsed is not JsonObject extraObj)
        {
            throw new ArgumentException("ExtraBodyJson must be a valid JSON object.", nameof(extraBodyJson));
        }

        MergeJsonObjects(target, extraObj);
    }

    private static void MergeJsonObjects(JsonObject target, JsonObject source)
    {
        foreach (var kvp in source)
        {
            if (kvp.Value is JsonObject sourceChild && target[kvp.Key] is JsonObject targetChild)
            {
                MergeJsonObjects(targetChild, sourceChild);
            }
            else
            {
                target[kvp.Key] = kvp.Value?.DeepClone();
            }
        }
    }

    private static bool TryExtractSseData(string line, out string data)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            data = string.Empty;
            return false;
        }

        data = line["data:".Length..].Trim();
        return data.Length > 0;
    }

    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int? TryGetInt32(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetInt32(out var value)
            ? value
            : null;

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string url,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var snippet = errorBody.Length > 500 ? errorBody[..500] : errorBody;
        throw new HttpRequestException(
            $"Claude request to '{url}' failed with HTTP {(int)response.StatusCode} ({response.StatusCode}): {snippet}",
            inner: null,
            statusCode: response.StatusCode);
    }
}
